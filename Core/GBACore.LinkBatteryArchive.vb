Imports System.IO
Imports System.Security.Cryptography

Partial Public Class GBACore
    Private Shared ReadOnly LinkBatteryMagic As Byte() = Text.Encoding.ASCII.GetBytes("VBGACART")

    ' La geometria è quella effettivamente rivelata dal DMA. Non inventare un chip
    ' da 8 KiB per una EEPROM non ancora usata. Il formato è di batteria, non di CPU.
    Private Function CartridgeImage() As Byte()
        Dim memory = BatteryData()
        If memory Is Nothing OrElse (CartBackupType = BackupMediaType.EEPROM AndAlso eepromSize = 0) Then Return Array.Empty(Of Byte)()
        Return memory.AsSpan(0, BatteryLength(memory)).ToArray()
    End Function

    Private Function ClockImage() As Byte()
        If Not rtc.Present Then Return Array.Empty(Of Byte)()
        Using buffer As New MemoryStream(), writer As New BinaryWriter(buffer)
            rtc.Battery(New StateStream(writer), cartridgeId)
            Return buffer.ToArray()
        End Using
    End Function

    Private Shared Sub CheckCartridgeImage(bytes As Byte(), media As BackupMediaType)
        Dim ok As Boolean
        Select Case media
            Case BackupMediaType.None : ok = bytes.Length = 0
            Case BackupMediaType.SRAM : ok = bytes.Length = 32768
            Case BackupMediaType.FLASH, BackupMediaType.FLASH512 : ok = bytes.Length = 65536
            Case BackupMediaType.FLASH1M : ok = bytes.Length = 131072
            Case BackupMediaType.EEPROM : ok = bytes.Length = 0 OrElse bytes.Length = 512 OrElse bytes.Length = 8192
        End Select
        If Not ok Then Throw New InvalidDataException("Geometria della memoria di cartuccia non valida.")
    End Sub

    Private Shared Function PrepareBatteryClock(bytes As Byte(), romId As Byte()) As CartridgeRtc
        If bytes.Length = 0 Then Return Nothing
        Dim clock As New CartridgeRtc With {.Present = True}
        Using reader As New BinaryReader(New MemoryStream(bytes, writable:=False))
            clock.Battery(New StateStream(reader), romId)
        End Using
        Return clock
    End Function

    Private Sub InstallCartridgeImage(bytes As Byte(), clock As CartridgeRtc)
        If bytes.Length > 0 Then Array.Copy(bytes, BatteryData(), bytes.Length)
        If CartBackupType = BackupMediaType.EEPROM Then
            eepromSize = bytes.Length
            eepromUnprobedImage = False
        End If
        If clock IsNot Nothing Then rtc = clock
        batteryTemplate = Nothing
        ClearBatteryChanges()
    End Sub

    Partial Public NotInheritable Class MultiplayerCable
        Private bank As CartridgeBank

        Public ReadOnly Property HasCartridgeArchive As Boolean
            Get
                Return bank IsNot Nothing
            End Get
        End Property

        ' Opt-in. Caricare prima di eseguire i giochi, mai iniettare una batteria in una ROM già avviata.
        Public Sub OpenCartridgeArchive(path As String)
            OpenBank(path, Nothing)
        End Sub

        ' Direct launch from an inspected roster must not silently create a missing
        ' bank or use different progress with otherwise identical cartridge identities.
        Public Sub OpenVerifiedCartridgeArchive(expected As CartridgeExchange)
            ArgumentNullException.ThrowIfNull(expected)
            OpenBank(expected.ArchivePath, expected)
        End Sub

        Private Sub OpenBank(path As String, expected As CartridgeExchange)
            CheckBoundary()
            If bank IsNot Nothing Then Throw New InvalidOperationException("Archivio cartucce già aperto.")
            If target <> 0 OrElse members.Any(Function(c) c.TotalCycles <> 0 OrElse c.cartridgeBytes <= 0 OrElse
                                                            Not c.IsRunning OrElse c.BatteryModified) Then
                Throw New InvalidOperationException("Aprire l'archivio al nuovo avvio, prima di eseguire i GBA.")
            End If
            bank = CartridgeBank.Open(path, members, expected)
        End Sub

        Friend Function CurrentCartridgeView() As CartridgeExchange
            CheckBoundary()
            Return bank?.CommittedView()
        End Function

        ' Maschera dei posti modificati. Tutte le scritture sono eseguite sul thread proprietario.
        Public Function FlushCartridgeArchive() As Integer
            CheckBoundary()
            Return If(bank Is Nothing, 0, bank.Flush(members))
        End Function

        Public Sub CloseCartridgeArchive(Optional discardPending As Boolean = False)
            CheckBoundary()
            If bank Is Nothing Then Return
            If Not discardPending Then bank.Flush(members)
            bank.Dispose()
            bank = Nothing
        End Sub
    End Class

    Partial Private NotInheritable Class CartridgeBank
        Implements IDisposable
        Private Const Version As Integer = 1
        Friend Const MaxBytes As Integer = 4 * (131072 + 256) + 128

        Friend NotInheritable Class Entry
            Public ReadOnly Media As BackupMediaType
            Public ReadOnly RomId, Raw, Clock As Byte()

            Public Sub New(media As BackupMediaType, romId As Byte(), data As Byte(), rtcData As Byte())
                Me.Media = media
                Me.RomId = romId
                Raw = data
                Clock = rtcData
            End Sub

            Public Function WithImages(data As Byte(), rtcData As Byte()) As Entry
                Return New Entry(Media, RomId, data, rtcData)
            End Function
        End Class

        Private ReadOnly location As String
        Private ReadOnly lease As FileStream
        Private entries As Entry()
        Private previous As Byte()

        Private Sub New(path As String, handle As FileStream)
            location = path
            lease = handle
        End Sub

        Friend Shared Function BankPath(path As String) As String
            Dim location = System.IO.Path.GetFullPath(path)
            If Not String.Equals(System.IO.Path.GetExtension(location), ".gbacarts", StringComparison.OrdinalIgnoreCase) Then
                Throw New ArgumentException("Per i progressi multiplayer scegliere un archivio .gbacarts.", NameOf(path))
            End If
            Return location
        End Function

        Friend Shared Function LeaseFile(location As String) As FileStream
            Return New FileStream(location & ".lock", FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None)
        End Function

        Friend Function CommittedView() As CartridgeExchange
            ' Flush always replaces (never mutates) these arrays. Carry the actual
            ' committed generation out of the game without reopening an unlocked path.
            Return CartridgeExchange.FromContents(location, previous)
        End Function

        Public Shared Function Open(path As String, machines As GBACore(), expected As CartridgeExchange) As CartridgeBank
            Dim location = BankPath(path)
            ' Un file di coordinamento separato rimane valido anche quando l'archivio è sostituito.
            ' Non troncarlo né cancellarlo: il lock è l'handle OS, non la presenza del nome.
            Dim handle = LeaseFile(location)
            Dim result As New CartridgeBank(location, handle)
            Try
                Dim data As Byte()
                Try
                    data = ReadBounded(location, MaxBytes)
                Catch ex As FileNotFoundException When expected Is Nothing
                    result.entries = machines.Select(Function(c) New Entry(c.CartBackupType, c.cartridgeId, c.CartridgeImage(), c.ClockImage())).ToArray()
                    result.previous = Encode(result.entries)
                    WriteAtomic(location, result.previous, replace:=False)
                    Return result
                End Try
                expected?.ConfirmContents(data) ' Rechecked under the same lease used for playing.
                result.Install(data, machines)
                Return result
            Catch
                result.Dispose()
                Throw
            End Try
        End Function

        Private Shared Function ReadBlock(reader As BinaryReader, limit As Integer) As Byte()
            Dim length = reader.ReadInt32()
            If length < 0 OrElse length > limit OrElse length > reader.BaseStream.Length - reader.BaseStream.Position Then
                Throw New InvalidDataException("Lunghezza non valida nell'archivio cartucce.")
            End If
            Return reader.ReadBytes(length)
        End Function

        Friend Shared Function Encode(images As Entry()) As Byte()
            Using buffer As New MemoryStream(), writer As New BinaryWriter(buffer)
                writer.Write(LinkBatteryMagic)
                writer.Write(Version)
                writer.Write(CByte(images.Length))
                For i = 0 To images.Length - 1
                    Dim record = images(i)
                    writer.Write(CByte(i + 1))
                    writer.Write(CByte(record.Media))
                    writer.Write(record.RomId)
                    writer.Write(record.Raw.Length)
                    writer.Write(record.Raw)
                    writer.Write(record.Clock.Length)
                    writer.Write(record.Clock)
                Next
                Dim size = CInt(buffer.Length)
                If size + DigestSize > MaxBytes Then Throw New InvalidDataException("Archivio cartucce troppo grande.")
                writer.Write(SHA256.HashData(buffer.GetBuffer().AsSpan(0, size)))
                Return buffer.ToArray()
            End Using
        End Function

        Friend Shared Function Decode(data As Byte(), ByRef clocks As CartridgeRtc()) As Entry()
            Dim size = data.Length - DigestSize
            If size < LinkBatteryMagic.Length + 5 OrElse Not data.AsSpan(0, LinkBatteryMagic.Length).SequenceEqual(LinkBatteryMagic) Then
                Throw New InvalidDataException("Non è un archivio progressi multiplayer.")
            End If
            If Not SHA256.HashData(data.AsSpan(0, size)).AsSpan().SequenceEqual(data.AsSpan(size)) Then
                Throw New InvalidDataException("Archivio cartucce incompleto o danneggiato.")
            End If
            Using reader As New BinaryReader(New MemoryStream(data, 0, size, writable:=False))
                reader.BaseStream.Position = LinkBatteryMagic.Length
                If reader.ReadInt32() <> Version Then Throw New InvalidDataException("Versione dell'archivio non supportata.")
                Dim count = CInt(reader.ReadByte())
                If count < 2 OrElse count > 4 Then Throw New InvalidDataException("Numero di posti non valido.")
                Dim prepared(count - 1) As Entry
                ReDim clocks(count - 1)
                For i = 0 To count - 1
                    If reader.ReadByte() <> i + 1 Then Throw New InvalidDataException("Ordine dei posti non valido.")
                    Dim media = CType(reader.ReadByte(), BackupMediaType), romId = reader.ReadBytes(DigestSize)
                    If romId.Length <> DigestSize Then Throw New EndOfStreamException()
                    Dim raw = ReadBlock(reader, 131072), clock = ReadBlock(reader, 128)
                    CheckCartridgeImage(raw, media)
                    clocks(i) = PrepareBatteryClock(clock, romId)
                    prepared(i) = New Entry(media, romId, raw, clock)
                Next
                If reader.BaseStream.Position <> size Then Throw New InvalidDataException("Dati inattesi dopo l'ultima cartuccia.")
                Return prepared
            End Using
        End Function

        Private Sub Install(data As Byte(), machines As GBACore())
            Dim clocks As CartridgeRtc() = Nothing
            Dim prepared = Decode(data, clocks)
            If prepared.Length <> machines.Length Then Throw New InvalidDataException("Numero di giocatori diverso dall'archivio.")
            For i = 0 To machines.Length - 1
                Dim c = machines(i), record = prepared(i)
                If record.Media <> c.CartBackupType OrElse Not record.RomId.AsSpan().SequenceEqual(c.cartridgeId) OrElse
                   c.HasRtc <> (clocks(i) IsNot Nothing) Then
                    Throw New InvalidDataException($"P{i + 1}: cartuccia o tipo di memoria diverso dall'archivio.")
                End If
            Next
            ' Nessuna cartuccia viene toccata prima di aver validato anche l'ultimo posto e il suo RTC.
            For i = 0 To machines.Length - 1
                machines(i).InstallCartridgeImage(prepared(i).Raw, clocks(i))
            Next
            entries = prepared
            previous = data
        End Sub

        Public Function Flush(machines As GBACore()) As Integer
            Dim updated = DirectCast(entries.Clone(), Entry())
            Dim mask As Integer = 0
            For i = 0 To machines.Length - 1
                Dim c = machines(i)
                If Not c.rawBatteryDirty AndAlso Not c.rtc.Dirty Then Continue For
                ' Dopo un rewind usare il record su disco per posti/componenti non riscritti dal gioco.
                Dim raw = If(c.rawBatteryDirty, c.CartridgeImage(), entries(i).Raw)
                Dim clock = If(c.rtc.Dirty, c.ClockImage(), entries(i).Clock)
                updated(i) = entries(i).WithImages(raw, clock)
                mask = mask Or (1 << i)
            Next
            If mask = 0 Then Return 0
            If Not ReadBounded(location, MaxBytes).AsSpan().SequenceEqual(previous) Then
                Throw New IOException("L'archivio è cambiato fuori dalla sessione: copia esterna non sovrascritta.")
            End If
            Dim nextImage = Encode(updated)
            If Not nextImage.AsSpan().SequenceEqual(previous) Then WriteAtomic(location, nextImage)
            entries = updated
            previous = nextImage
            For i = 0 To machines.Length - 1
                If (mask And (1 << i)) <> 0 Then machines(i).ClearBatteryChanges()
            Next
            Return mask
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            lease.Dispose()
        End Sub
    End Class
End Class
