Imports System.IO
Imports System.Security.Cryptography

Partial Public Class GBACore
    Partial Public NotInheritable Class MultiplayerCable
        ' No live cores or file handles are kept while the player locates the ROMs.
        ' Opening, searching and restoring never attach a cartridge archive.
        Public NotInheritable Class LinkCheckpoint
            Inherits RomRoster

            Private ReadOnly fileId As Byte()
            Private ReadOnly fileSize As Integer
            Private ReadOnly romIds As String()
            Private ReadOnly stopped As Boolean()
            Public ReadOnly Property CheckpointPath As String
            Public ReadOnly Property Kind As LocalCableKind
            Public ReadOnly Property CompletedTransfers As Long
            Public ReadOnly Property TransferInProgress As Boolean
            Public ReadOnly Property BiosSha256 As String ' Nothing for HLE.

            Public Overrides ReadOnly Property SeatCount As Integer
                Get
                    Return romIds.Length
                End Get
            End Property

            Public Overrides Function RomSha256(seat As Integer) As String
                If seat < 1 OrElse seat > SeatCount Then Throw New ArgumentOutOfRangeException(NameOf(seat))
                Return romIds(seat - 1)
            End Function

            Public Function IsStopped(seat As Integer) As Boolean
                If seat < 1 OrElse seat > SeatCount Then Throw New ArgumentOutOfRangeException(NameOf(seat))
                Return stopped(seat - 1)
            End Function

            Public Shared Function Open(path As String) As LinkCheckpoint
                Dim full = System.IO.Path.GetFullPath(path)
                Select Case System.IO.Path.GetExtension(full).ToLowerInvariant()
                    Case ".gbalink" : Return New LinkCheckpoint(full, ReadBounded(full, MaxPairBytes), False)
                    Case ".gbagroup" : Return New LinkCheckpoint(full, ReadBounded(full, GroupFileLimit(4)), True)
                    Case Else : Throw New InvalidDataException("Scegli un checkpoint .gbalink o .gbagroup, non un archivio progressi o uno slot singolo.")
                End Select
            End Function

            Private Sub New(path As String, data As Byte(), group As Boolean)
                Dim slots As PreparedSlot()
                If group Then
                    Dim state = DecodeGroup(data, Nothing)
                    slots = state.Slots
                    Kind = LocalCableKind.Multiplayer
                    CompletedTransfers = state.Completed
                    TransferInProgress = state.Joined > 0
                Else
                    Dim pair = DecodePair(data, Nothing)
                    slots = {pair.A, pair.B}
                    Kind = pair.Kind
                    CompletedTransfers = pair.Wire.Count
                    Select Case Kind
                        Case LocalCableKind.Multiplayer
                            TransferInProgress = pair.Wire.Phase <> PairParticipants.Idle
                        Case LocalCableKind.NormalSerial
                            TransferInProgress = pair.Serial.Driver <> 0
                        Case LocalCableKind.Uart
                            TransferInProgress = pair.PortA.TxLength > 0 OrElse pair.PortB.TxLength > 0 OrElse
                                                 pair.PortA.RxPhase >= 0 OrElse pair.PortB.RxPhase >= 0
                    End Select
                End If
                Dim firmware = slots(0).BiosId
                If slots.Any(Function(s) Not s.BiosId.SequenceEqual(firmware)) Then
                    Throw New InvalidDataException("I GBA del checkpoint richiedono firmware diversi. L'apertura diretta richiede un solo BIOS o HLE per tutti.")
                End If
                If firmware.Any(Function(b) b <> 0) Then BiosSha256 = Convert.ToHexString(firmware)
                romIds = slots.Select(Function(s) Convert.ToHexString(s.RomId)).ToArray()
                stopped = slots.Select(Function(s) s.Staged.IsStopped).ToArray()
                CheckpointPath = path
                fileSize = data.Length
                fileId = SHA256.HashData(data)
            End Sub

            Public Sub VerifyFirmware(bios As String)
                If BiosSha256 Is Nothing Then
                    If bios IsNot Nothing Then Throw New InvalidDataException("Questo checkpoint richiede HLE, senza BIOS.")
                    Return
                End If
                If bios Is Nothing Then Throw New InvalidDataException("Seleziona il BIOS usato per questo checkpoint.")
                Dim data = ReadBounded(bios, 16384)
                If data.Length <> 16384 OrElse Convert.ToHexString(SHA256.HashData(data)) <> BiosSha256 Then
                    Throw New InvalidDataException("Il BIOS non corrisponde a quello del checkpoint.")
                End If
            End Sub

            Private Function CurrentBytes() As Byte()
                Dim data = ReadBounded(CheckpointPath, fileSize)
                If Not SHA256.HashData(data).AsSpan().SequenceEqual(fileId) Then
                    Throw New IOException("Il checkpoint è cambiato: riaprilo prima di continuare.")
                End If
                Return data
            End Function

            Friend Overrides Sub VerifySource(Optional checkRoms As Action = Nothing)
                CurrentBytes()
                checkRoms?.Invoke()
            End Sub

            Public Sub Restore(cable As MultiplayerCable)
                ArgumentNullException.ThrowIfNull(cable)
                cable.CheckBoundary()
                If cable.HasCartridgeArchive Then Throw New InvalidOperationException("Apri il checkpoint senza un archivio progressi collegato.")
                If cable.Kind <> Kind OrElse cable.PlayerCount <> SeatCount Then Throw New InvalidDataException("Cavo o numero di giocatori non corrispondente al checkpoint.")
                ' Re-read once, then use these exact bytes for both validation and restore.
                ' Even another valid save of the same games is not the selected frame.
                Dim data = CurrentBytes()
                If SeatCount = 2 Then cable.RestorePair(data) Else cable.RestoreGroup(data)
            End Sub
        End Class
    End Class
End Class
