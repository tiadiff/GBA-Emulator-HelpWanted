Imports System.IO
Imports System.Security.Cryptography

Partial Public Class GBACore
    ' Immutable view of a closed cartridge bank. Recheck its exact contents under a
    ' session lease at commit time; dialogs and callers never hold a game open.
    Partial Public NotInheritable Class CartridgeExchange
        Inherits RomRoster

        Private ReadOnly location As String
        Private ReadOnly snapshot As Byte()
        Private ReadOnly records As CartridgeBank.Entry()

        Private Sub New(source As String, data As Byte(), entries As CartridgeBank.Entry())
            location = source
            snapshot = data
            records = entries
        End Sub

        Public ReadOnly Property ArchivePath As String
            Get
                Return location
            End Get
        End Property

        Public Overrides ReadOnly Property SeatCount As Integer
            Get
                Return records.Length
            End Get
        End Property

        Public NotInheritable Class SeatInfo
            Public ReadOnly Property Number As Integer
            Public ReadOnly Property Media As BackupMediaType
            Public ReadOnly Property RomSha256 As String
            Public ReadOnly Property DataBytes As Integer
            Public ReadOnly Property HasClock As Boolean

            Friend Sub New(number As Integer, media As BackupMediaType, fingerprint As String, size As Integer, clock As Boolean)
                Me.Number = number
                Me.Media = media
                RomSha256 = fingerprint
                DataBytes = size
                HasClock = clock
            End Sub
        End Class

        Private Function Record(seat As Integer) As CartridgeBank.Entry
            If seat < 1 OrElse seat > records.Length Then Throw New ArgumentOutOfRangeException(NameOf(seat), "Posto non presente nell'archivio.")
            Return records(seat - 1)
        End Function

        Public Overrides Function RomSha256(seat As Integer) As String
            Return Convert.ToHexString(Record(seat).RomId)
        End Function

        Friend Overrides Sub VerifySource(Optional checkRoms As Action = Nothing)
            Using guard = CartridgeBank.LeaseFile(location)
                CheckUnchanged()
                checkRoms?.Invoke()
            End Using
        End Sub

        Public Function Describe(seat As Integer) As SeatInfo
            Dim entry = Record(seat)
            Return New SeatInfo(seat, entry.Media, Convert.ToHexString(entry.RomId), entry.Raw.Length, entry.Clock.Length <> 0)
        End Function

        Public Shared Function OpenArchive(path As String) As CartridgeExchange
            Dim source = CartridgeBank.BankPath(path)
            If Not File.Exists(source) Then Throw New FileNotFoundException("Scegliere un archivio progressi già esistente.", source)
            Using guard = CartridgeBank.LeaseFile(source)
                Return FromContents(source, ReadBounded(source, CartridgeBank.MaxBytes))
            End Using
        End Function

        Friend Shared Function FromContents(source As String, data As Byte()) As CartridgeExchange
            Dim clocks As CartridgeRtc() = Nothing
            Dim entries = CartridgeBank.Decode(data, clocks)
            Return New CartridgeExchange(source, data, entries)
        End Function

        Private Sub CheckUnchanged()
            ConfirmContents(ReadBounded(location, CartridgeBank.MaxBytes))
        End Sub

        Friend Sub ConfirmContents(data As Byte())
            If Not data.AsSpan().SequenceEqual(snapshot) Then
                Throw New IOException("L'archivio è cambiato: riaprirlo e ricontrollare il posto prima di trasferire.")
            End If
        End Sub

        Public Sub VerifyRom(seat As Integer, rom As String)
            Dim entry = Record(seat)
            Using file As New FileStream(rom, FileMode.Open, FileAccess.Read, FileShare.Read)
                If file.Length < 1 OrElse file.Length > 32 * 1024 * 1024 OrElse
                   Not SHA256.HashData(file).AsSpan().SequenceEqual(entry.RomId) Then
                    Throw New InvalidDataException($"La ROM selezionata non corrisponde al posto P{seat}.")
                End If
            End Using
        End Sub

        Private Shared Function HasExtension(path As String, extension As String) As Boolean
            Return String.Equals(System.IO.Path.GetExtension(path), extension, StringComparison.OrdinalIgnoreCase)
        End Function

        Private Shared Function Occupied(path As String) As Boolean
            Return File.Exists(path) OrElse Directory.Exists(path)
        End Function

        Private Shared Sub CheckRawImport(entry As CartridgeBank.Entry, raw As Byte())
            If entry.Media = BackupMediaType.None Then Throw New InvalidDataException("Questa cartuccia non ha memoria di salvataggio.")
            CheckCartridgeImage(raw, entry.Media)
            If entry.Media = BackupMediaType.EEPROM AndAlso entry.Raw.Length <> 0 AndAlso raw.Length <> entry.Raw.Length Then
                Throw New InvalidDataException("Capacità EEPROM diversa da quella già rilevata per questo posto.")
            End If
        End Sub

        ' A raw save has no ROM ID: the user identifies its origin. We validate
        ' the chosen ROM, media geometry and RTC identity, never guess or truncate.
        Public Sub ImportSeat(seat As Integer, rom As String, singleSave As String, newArchive As String)
            Dim entry = Record(seat), destination = CartridgeBank.BankPath(newArchive)
            If String.Equals(location, destination, StringComparison.OrdinalIgnoreCase) OrElse Occupied(destination) Then
                Throw New IOException("L'importazione richiede un nuovo nome: nessun archivio verrà sovrascritto.")
            End If
            Using guard = CartridgeBank.LeaseFile(location)
                CheckUnchanged()
                VerifyRom(seat, rom)
                Dim raw = entry.Raw, clock = entry.Clock
                If HasExtension(singleSave, ".rtc") Then
                    If clock.Length = 0 Then Throw New InvalidDataException("Il posto selezionato non ha un orologio.")
                    clock = ReadBounded(singleSave, 128)
                    PrepareBatteryClock(clock, entry.RomId)
                ElseIf HasExtension(singleSave, ".sav") Then
                    raw = ReadBounded(singleSave, 131072)
                    CheckRawImport(entry, raw)
                    Dim adjacent = OptionalBattery(System.IO.Path.ChangeExtension(singleSave, ".rtc"), 128)
                    If adjacent IsNot Nothing Then
                        If clock.Length = 0 Then Throw New InvalidDataException("File RTC accanto al salvataggio, ma il posto non ha un orologio.")
                        PrepareBatteryClock(adjacent, entry.RomId)
                        clock = adjacent
                    End If
                Else
                    Throw New ArgumentException("Selezionare un salvataggio batteria o un file RTC, non un checkpoint.", NameOf(singleSave))
                End If
                Dim copy = DirectCast(records.Clone(), CartridgeBank.Entry())
                copy(seat - 1) = entry.WithImages(raw, clock)
                Dim encoded = CartridgeBank.Encode(copy)
                Using destinationLease = CartridgeBank.LeaseFile(destination)
                    WriteAtomic(destination, encoded, replace:=False)
                End Using
            End Using
        End Sub

        ' Publish a whole new directory in one rename. The destination and all
        ' pre-existing files are off limits, including an existing empty folder.
        Public Function ExportSeat(seat As Integer, rom As String, newDirectory As String) As String()
            Dim entry = Record(seat)
            If entry.Raw.Length = 0 AndAlso entry.Clock.Length = 0 Then
                Throw New InvalidOperationException("Nessun dato batteria o RTC da esportare per questo posto.")
            End If
            Dim destination = System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(newDirectory))
            Dim parent = System.IO.Path.GetDirectoryName(destination)
            If String.IsNullOrEmpty(parent) OrElse Not Directory.Exists(parent) Then Throw New DirectoryNotFoundException("La cartella superiore non esiste.")
            If Occupied(destination) Then Throw New IOException("Scegliere una cartella nuova: la destinazione esiste già.")
            Dim stem = System.IO.Path.GetFileNameWithoutExtension(rom)
            If String.IsNullOrWhiteSpace(stem) Then Throw New ArgumentException("Nome ROM non utilizzabile per l'esportazione.", NameOf(rom))
            Using guard = CartridgeBank.LeaseFile(location)
                CheckUnchanged()
                VerifyRom(seat, rom)
                Dim stage = System.IO.Path.Combine(parent, ".vb-gba-export-" & Guid.NewGuid().ToString("N"))
                Dim created As New List(Of String)()
                Dim outputs As New List(Of String)()
                Directory.CreateDirectory(stage)
                Try
                    If entry.Raw.Length > 0 Then WriteExport(stage, destination, stem & ".sav", entry.Raw, created, outputs)
                    If entry.Clock.Length > 0 Then WriteExport(stage, destination, stem & ".rtc", entry.Clock, created, outputs)
                    PublishDirectory(stage, destination)
                    Return outputs.ToArray()
                Finally
                    If Directory.Exists(stage) Then
                        For Each filePath In created
                            File.Delete(filePath)
                        Next
                        Directory.Delete(stage, recursive:=False)
                    End If
                End Try
            End Using
        End Function

        Private Shared Sub PublishDirectory(stage As String, destination As String)
            ' Files may be held briefly after flush/close on Windows. Retry the
            ' same non-replacing rename only; never remove a competing destination.
            For attempt = 0 To 4
                Try
                    Directory.Move(stage, destination)
                    Return
                Catch ex As Exception When attempt < 4 AndAlso Not Occupied(destination) AndAlso
                    (TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException) AndAlso
                    ((ex.HResult And &HFFFF) = 5 OrElse (ex.HResult And &HFFFF) = 32 OrElse (ex.HResult And &HFFFF) = 33)
                    Threading.Thread.Sleep(10 << attempt)
                End Try
            Next
        End Sub

        Private Shared Sub WriteExport(stage As String, destination As String, name As String, data As Byte(),
                                       created As List(Of String), outputs As List(Of String))
            Dim path = System.IO.Path.Combine(stage, name)
            Using file As New FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                created.Add(path)
                file.Write(data)
                file.Flush(True)
            End Using
            outputs.Add(System.IO.Path.Combine(destination, name))
        End Sub
    End Class
End Class
