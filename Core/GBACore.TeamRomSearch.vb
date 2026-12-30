Imports System.Diagnostics
Imports System.IO
Imports System.Security.Cryptography
Imports System.Threading

Partial Public Class GBACore
    ' An immutable seat list. Archives hold a lease for final verification;
    ' read-only checkpoints are bound to the exact file that was inspected.
    Public MustInherit Class RomRoster
        Friend Sub New()
        End Sub

        Public MustOverride ReadOnly Property SeatCount As Integer
        Public MustOverride Function RomSha256(seat As Integer) As String
        Friend MustOverride Sub VerifySource(Optional checkRoms As Action = Nothing)

        Private Const RomFileLimit As Integer = 32 * 1024 * 1024
        Private Const SearchEntryLimit As Integer = 50000
        Private Const IgnoredAttributes As FileAttributes = FileAttributes.Hidden Or FileAttributes.System Or
            FileAttributes.ReparsePoint Or FileAttributes.Offline

        Public Structure RomScanProgress
            Public ReadOnly Folders, Hashed, Skipped, Found, Needed As Integer

            Friend Sub New(folders As Integer, hashed As Integer, skipped As Integer, found As Integer, needed As Integer)
                Me.Folders = folders
                Me.Hashed = hashed
                Me.Skipped = skipped
                Me.Found = found
                Me.Needed = needed
            End Sub
        End Structure

        ' A plan belongs to this exact source. No paths or index are persisted.
        Public NotInheritable Class RomMatches
            Public ReadOnly Property Source As RomRoster
            Public ReadOnly Property Archive As CartridgeExchange
                Get
                    Return TryCast(Source, CartridgeExchange)
                End Get
            End Property
            Public ReadOnly Property LibraryFolder As String
            Public ReadOnly Property Summary As RomScanProgress
            Private ReadOnly paths As String()

            Friend Sub New(source As RomRoster, folder As String, summary As RomScanProgress, ordered As String())
                Me.Source = source
                LibraryFolder = folder
                Me.Summary = summary
                paths = ordered
            End Sub

            Public ReadOnly Property Complete As Boolean
                Get
                    Return Summary.Found = Summary.Needed
                End Get
            End Property

            Public Function PathForSeat(number As Integer) As String
                If number < 1 OrElse number > paths.Length Then Throw New ArgumentOutOfRangeException(NameOf(number))
                Return paths(number - 1)
            End Function

            Public Function PathsForLaunch(Optional cancel As CancellationToken = Nothing) As String()
                cancel.ThrowIfCancellationRequested()
                If Not Complete Then Throw New InvalidOperationException("Mancano una o più ROM: nessun GBA è stato avviato.")
                Source.VerifySource(Sub() VerifyRoms(cancel))
                cancel.ThrowIfCancellationRequested()
                Return DirectCast(paths.Clone(), String())
            End Function

            Private Sub VerifyRoms(cancel As CancellationToken)
                Dim checkedIds As New HashSet(Of String)(StringComparer.Ordinal)
                Dim buffer(65535) As Byte
                For seat = 1 To paths.Length
                    Dim id = Source.RomSha256(seat), file = PathForSeat(seat)
                    If Not checkedIds.Add(id) Then Continue For
                    cancel.ThrowIfCancellationRequested()
                    CheckDirectoryChain(System.IO.Path.GetDirectoryName(file))
                    If (System.IO.File.GetAttributes(file) And IgnoredAttributes) <> 0 OrElse
                       Not String.Equals(ContentId(file, buffer, cancel), id, StringComparison.Ordinal) Then
                        Throw New InvalidDataException($"P{seat}: ROM cambiata o non disponibile; ripetere la ricerca.")
                    End If
                Next
            End Sub
        End Class

        Private Shared Sub CheckDirectoryChain(folder As String)
            Dim item As New DirectoryInfo(folder)
            While item IsNot Nothing
                Dim attrs = System.IO.File.GetAttributes(item.FullName)
                If (attrs And (FileAttributes.ReparsePoint Or FileAttributes.Offline)) <> 0 Then
                    Throw New IOException("Selezionare una cartella locale disponibile, non un collegamento o un percorso offline.")
                End If
                item = item.Parent
            End While
        End Sub

        Private Shared Function ScanRoot(folder As String) As String
            If String.IsNullOrWhiteSpace(folder) Then Throw New ArgumentException("Scegliere una cartella di ROM.", NameOf(folder))
            Dim full = Path.TrimEndingDirectorySeparator(Path.GetFullPath(folder))
            Dim drive = Path.GetPathRoot(full)
            If full.StartsWith("\\", StringComparison.Ordinal) OrElse String.Equals(full, Path.TrimEndingDirectorySeparator(drive), StringComparison.OrdinalIgnoreCase) OrElse
               New DriveInfo(drive).DriveType = DriveType.Network Then
                Throw New ArgumentException("Scegliere una cartella locale dedicata alle ROM, non un disco intero o una condivisione.", NameOf(folder))
            End If
            CheckDirectoryChain(full)
            Dim attributes = System.IO.File.GetAttributes(full)
            If (attributes And FileAttributes.Directory) = 0 OrElse (attributes And IgnoredAttributes) <> 0 Then
                Throw New IOException("La cartella ROM non è disponibile per la ricerca.")
            End If
            Return full
        End Function

        Private Shared Function ContentId(file As String, buffer As Byte(), cancel As CancellationToken) As String
            Using input As New FileStream(file, FileMode.Open, FileAccess.Read, FileShare.Read, buffer.Length, FileOptions.SequentialScan)
                Dim remaining = input.Length
                If remaining < 1 OrElse remaining > RomFileLimit Then Return Nothing
                Using hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256)
                    While remaining > 0
                        cancel.ThrowIfCancellationRequested()
                        Dim size = input.Read(buffer, 0, CInt(Math.Min(CLng(buffer.Length), remaining)))
                        If size = 0 Then Throw New EndOfStreamException("La ROM è cambiata durante la lettura.")
                        hash.AppendData(buffer, 0, size)
                        remaining -= size
                    End While
                    If input.ReadByte() <> -1 Then Throw New IOException("La ROM è cambiata durante la lettura.")
                    Return Convert.ToHexString(hash.GetHashAndReset())
                End Using
            End Using
        End Function

        Public Function FindTeamRoms(folder As String, Optional recursive As Boolean = True,
                                     Optional cancel As CancellationToken = Nothing,
                                     Optional progress As IProgress(Of RomScanProgress) = Nothing) As RomMatches
            cancel.ThrowIfCancellationRequested()
            Dim root = ScanRoot(folder)
            VerifySource()
            Dim ids = Enumerable.Range(1, SeatCount).Select(Function(i) RomSha256(i)).ToArray()
            Dim wanted As New HashSet(Of String)(ids, StringComparer.Ordinal)
            Dim matches As New Dictionary(Of String, String)(StringComparer.Ordinal)
            Dim queue As New Queue(Of String)()
            Dim options As New EnumerationOptions With {
                .RecurseSubdirectories = False, .AttributesToSkip = 0, .IgnoreInaccessible = False
            }
            Dim folders, hashed, skipped, seen As Integer
            Dim timer = Stopwatch.StartNew()
            Dim buffer(65535) As Byte
            Dim notify As Action(Of Boolean) = Sub(force)
                If progress Is Nothing OrElse (Not force AndAlso timer.ElapsedMilliseconds < 180) Then Return
                progress.Report(New RomScanProgress(folders, hashed, skipped, matches.Count, wanted.Count))
                timer.Restart()
            End Sub
            queue.Enqueue(root)
            notify(True)
            While queue.Count <> 0 AndAlso matches.Count < wanted.Count
                cancel.ThrowIfCancellationRequested()
                Dim directory = queue.Dequeue()
                Dim files As New List(Of String)(), children As New List(Of String)()
                Try
                    ' A directory could have changed since it was queued.
                    CheckDirectoryChain(directory)
                    If (System.IO.File.GetAttributes(directory) And IgnoredAttributes) <> 0 Then
                        skipped += 1
                        Continue While
                    End If
                    folders += 1
                    For Each item In New DirectoryInfo(directory).EnumerateFileSystemInfos("*", options)
                        cancel.ThrowIfCancellationRequested()
                        seen += 1
                        If seen > SearchEntryLimit Then Throw New InvalidOperationException("Troppi elementi: scegli una cartella ROM più piccola.")
                        Dim attrs = item.Attributes
                        If (attrs And IgnoredAttributes) <> 0 Then
                            skipped += 1
                        ElseIf (attrs And FileAttributes.Directory) <> 0 Then
                            If recursive Then children.Add(item.FullName)
                        ElseIf String.Equals(item.Extension, ".gba", StringComparison.OrdinalIgnoreCase) Then
                            files.Add(item.FullName)
                        End If
                        notify(False)
                    Next
                Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                    If directory = root Then Throw
                    skipped += 1
                    Continue While
                End Try
                files.Sort(StringComparer.Ordinal)
                children.Sort(StringComparer.Ordinal)
                For Each file In files
                    cancel.ThrowIfCancellationRequested()
                    Try
                        If (System.IO.File.GetAttributes(file) And IgnoredAttributes) <> 0 Then
                            skipped += 1
                            Continue For
                        End If
                        Dim newlyFound As Boolean = False
                        Dim id = ContentId(file, buffer, cancel)
                        If id Is Nothing Then
                            skipped += 1
                        Else
                            hashed += 1
                            If wanted.Contains(id) Then newlyFound = matches.TryAdd(id, file)
                        End If
                        notify(newlyFound OrElse (id IsNot Nothing AndAlso hashed = 1))
                    Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException
                        skipped += 1
                    End Try
                    If matches.Count = wanted.Count Then Exit For
                Next
                For Each child In children
                    queue.Enqueue(child)
                Next
            End While
            cancel.ThrowIfCancellationRequested()
            Dim ordered(ids.Length - 1) As String
            For i = 0 To ids.Length - 1
                matches.TryGetValue(ids(i), ordered(i))
            Next
            VerifySource()
            notify(True)
            cancel.ThrowIfCancellationRequested()
            Return New RomMatches(Me, root, New RomScanProgress(folders, hashed, skipped, matches.Count, wanted.Count), ordered)
        End Function
    End Class
End Class
