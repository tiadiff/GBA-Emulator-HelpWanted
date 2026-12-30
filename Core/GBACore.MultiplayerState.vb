Imports System.IO
Imports System.Security.Cryptography

Partial Public Class GBACore
    Private Shared ReadOnly PairMagic As Byte() = Text.Encoding.ASCII.GetBytes("VBGAPAIR")

    Partial Public NotInheritable Class MultiplayerCable
        Private Const PairVersion As Integer = 1
        Private Const FrameBytes As Integer = 240 * 160 * 4
        ' Due slot ordinari, i due ultimi frame e un piccolo header a lunghezza fissa.
        Private Const MaxPairBytes As Integer = 2 * (MaxSlotBytes + FrameBytes) + 128
        Private Const NoDeadline As Long = -1
        Private Enum Participants As Byte
            Idle = 0
            ParentOnly = 1
            Both = 2
        End Enum

        Private Structure WireState
            Public Phase As Participants
            Public Count, LeadA, LeadB, WaitA, WaitB As Long
            Public WordA, WordB As UShort
        End Structure

        Private Shared Function Remaining(c As GBACore) As Long
            Return If(c.multiDue = Long.MaxValue, NoDeadline, c.multiDue - c.masterClock)
        End Function

        Private Function Snapshot() As WireState
            Return New WireState With {
                .Count = exchanges, .Phase = If(Not active, Participants.Idle, If(withChild, Participants.Both, Participants.ParentOnly)),
                .LeadA = (parentCore.masterClock + parentOffset) - target, .LeadB = (childCore.masterClock + childOffset) - target,
                .WaitA = Remaining(parentCore), .WaitB = Remaining(childCore),
                .WordA = If(active, firstWord, 0US), .WordB = If(active, secondWord, 0US)
            }
        End Function

        Private Shared Sub CheckSchedule(s As WireState, a As GBACore, b As GBACore)
            Dim parentBusy = a.InMultiplayer() AndAlso (a.IO(&H128) And &H80) <> 0
            Dim childBusy = b.InMultiplayer() AndAlso (b.IO(&H128) And &H80) <> 0
            Dim ok = s.Count >= 0 AndAlso s.Count < Long.MaxValue \ 4
            For Each c In {a, b}
                ok = ok AndAlso c.masterClock >= 0 AndAlso c.masterClock < Long.MaxValue \ 4
            Next
            For Each lead In {s.LeadA, s.LeadB}
                ok = ok AndAlso lead >= 0 AndAlso lead <= Integer.MaxValue
            Next
            For Each wait In {s.WaitA, s.WaitB}
                ok = ok AndAlso (wait = NoDeadline OrElse (wait > 0 AndAlso wait <= CLng(Integer.MaxValue) + PairClocks(0)))
            Next
            Select Case s.Phase
                Case Participants.Idle
                    ' Un figlio armato può essere busy senza che esista alcuna scadenza.
                    ok = ok AndAlso Not parentBusy AndAlso s.WaitA = NoDeadline AndAlso s.WaitB = NoDeadline AndAlso
                         s.WordA = 0 AndAlso s.WordB = 0
                Case Participants.ParentOnly
                    ok = ok AndAlso parentBusy AndAlso Not a.IsStopped AndAlso s.WaitA > 0 AndAlso
                         s.WaitB = NoDeadline AndAlso s.WordB = &HFFFFUS
                Case Participants.Both
                    ok = ok AndAlso parentBusy AndAlso childBusy AndAlso Not a.IsStopped AndAlso Not b.IsStopped AndAlso
                         (s.WaitA > 0 OrElse s.WaitB > 0)
                Case Else
                    ok = False
            End Select
            If Not ok Then Throw New InvalidDataException("Stato del cavo incompatibile con i due GBA.")
        End Sub

        Private Shared Sub WriteWire(writer As BinaryWriter, s As WireState)
            writer.Write(CByte(s.Phase))
            writer.Write(s.Count)
            writer.Write(s.LeadA)
            writer.Write(s.LeadB)
            writer.Write(s.WaitA)
            writer.Write(s.WaitB)
            writer.Write(s.WordA)
            writer.Write(s.WordB)
        End Sub

        Private Shared Function ReadWire(reader As BinaryReader) As WireState
            Return New WireState With {
                .Phase = CType(reader.ReadByte(), Participants), .Count = reader.ReadInt64(),
                .LeadA = reader.ReadInt64(), .LeadB = reader.ReadInt64(),
                .WaitA = reader.ReadInt64(), .WaitB = reader.ReadInt64(),
                .WordA = reader.ReadUInt16(), .WordB = reader.ReadUInt16()
            }
        End Function

        Private Shared Sub WriteEndpoint(writer As BinaryWriter, c As GBACore)
            Dim slot = c.EncodeSlot()
            writer.Write(slot.Length)
            writer.Write(slot)
            ' Lo slot v6 contiene già l'ultimo schermo del core in STOP.
            If Not c.IsStopped Then
                Dim state As New StateStream(writer)
                state.Block(c.FramePixels)
            End If
        End Sub

        Private Shared Function ReadEndpoint(reader As BinaryReader, c As GBACore) As PreparedSlot
            Dim length = reader.ReadInt32()
            Dim stream = reader.BaseStream
            If length <= 0 OrElse length > MaxSlotBytes OrElse length > stream.Length - stream.Position Then
                Throw New InvalidDataException("Lunghezza dello slot di coppia non valida.")
            End If
            Dim slot = c.PrepareSlot(reader.ReadBytes(length), embedded:=True)
            If Not slot.Staged.IsStopped Then
                Dim state As New StateStream(reader)
                state.Block(slot.Staged.FramePixels)
            End If
            Return slot
        End Function

        ' Chiamare fra due Advance, sul thread che possiede la coppia.
        Public Sub SavePairState(path As String)
            CheckBoundary()
            If Not String.Equals(System.IO.Path.GetExtension(path), ".gbalink", StringComparison.OrdinalIgnoreCase) Then
                Throw New ArgumentException("Usare un file di coppia con estensione .gbalink.", NameOf(path))
            End If
            Dim wire = Snapshot()
            CheckSchedule(wire, parentCore, childCore)
            Using stream As New MemoryStream(), writer As New BinaryWriter(stream)
                writer.Write(PairMagic)
                writer.Write(PairVersion)
                WriteWire(writer, wire)
                WriteEndpoint(writer, parentCore)
                WriteEndpoint(writer, childCore)
                Dim length = CInt(stream.Length)
                If length + DigestSize > MaxPairBytes Then Throw New InvalidDataException("Salvataggio di coppia troppo grande.")
                writer.Write(SHA256.HashData(stream.GetBuffer().AsSpan(0, length)))
                WriteAtomic(path, stream.ToArray())
            End Using
        End Sub

        Public Sub LoadPairState(path As String)
            CheckBoundary()
            Dim data = ReadBounded(path, MaxPairBytes)
            Dim size = data.Length - DigestSize
            If size < PairMagic.Length + 4 OrElse Not data.Take(PairMagic.Length).SequenceEqual(PairMagic) Then
                Throw New InvalidDataException("Non è un salvataggio di coppia VB-GBA.")
            End If
            If Not SHA256.HashData(data.AsSpan(0, size)).AsSpan().SequenceEqual(data.AsSpan(size)) Then
                Throw New InvalidDataException("Salvataggio di coppia danneggiato o incompleto.")
            End If
            Using stream As New MemoryStream(data, 0, size, writable:=False), reader As New BinaryReader(stream)
                stream.Position = PairMagic.Length
                If reader.ReadInt32() <> PairVersion Then Throw New InvalidDataException("Versione del salvataggio di coppia non supportata.")
                Dim wire = ReadWire(reader)
                Dim a = ReadEndpoint(reader, parentCore)
                Dim b = ReadEndpoint(reader, childCore)
                If stream.Position <> size Then Throw New InvalidDataException("Dati inattesi dopo il secondo GBA.")
                CheckSchedule(wire, a.Staged, b.Staged)

                ' Nessun endpoint vivo è stato toccato prima della verifica completa.
                parentCore.ApplySlot(a)
                childCore.ApplySlot(b)
                Array.Copy(a.Staged.FramePixels, parentCore.FramePixels, parentCore.FramePixels.Length)
                Array.Copy(b.Staged.FramePixels, childCore.FramePixels, childCore.FramePixels.Length)
                ' Rioriginare il calendario comune mantiene gli anticipi delle istruzioni
                ' indivisibili e il disaccoppiamento di un core fermo in STOP.
                target = 0
                parentOffset = wire.LeadA - parentCore.masterClock
                childOffset = wire.LeadB - childCore.masterClock
                parentCore.multiDue = If(wire.WaitA = NoDeadline, Long.MaxValue, parentCore.masterClock + wire.WaitA)
                childCore.multiDue = If(wire.WaitB = NoDeadline, Long.MaxValue, childCore.masterClock + wire.WaitB)
                active = wire.Phase <> Participants.Idle
                withChild = wire.Phase = Participants.Both
                parentDone = wire.WaitA = NoDeadline
                childDone = wire.WaitB = NoDeadline
                firstWord = wire.WordA
                secondWord = wire.WordB
                exchanges = wire.Count
                ' I campioni già presentati al PC non fanno parte del checkpoint.
                If monitor IsNot Nothing Then monitor.StopOutput()
            End Using
        End Sub
    End Class
End Class
