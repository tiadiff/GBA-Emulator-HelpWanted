Imports System.IO
Imports System.Security.Cryptography

Partial Public Class GBACore
    Private Shared ReadOnly GroupMagic As Byte() = Text.Encoding.ASCII.GetBytes("VBGAGRP1")

    Partial Public NotInheritable Class MultiplayerCable
        Private Const GroupVersion As Integer = 1

        Private NotInheritable Class GroupSnapshot
            Public Completed As Long
            Public Joined As Integer
            Public ReadOnly Words(3) As UShort
            Public ReadOnly Leads As Long()
            Public ReadOnly Waits As Long()
            Public Slots As PreparedSlot()

            Public Sub New(count As Integer)
                Leads = New Long(count - 1) {}
                Waits = New Long(count - 1) {}
            End Sub
        End Class

        Private Sub CheckGroup()
            CheckBoundary()
            If members.Length < 3 Then Throw New InvalidOperationException("Questo salvataggio richiede un gruppo di tre o quattro GBA.")
        End Sub

        Private Shared Function GroupFileLimit(count As Integer) As Integer
            Return count * (MaxSlotBytes + FrameBytes) + 256
        End Function

        Private Function SnapshotGroup() As GroupSnapshot
            Dim state As New GroupSnapshot(members.Length) With {.Completed = exchanges, .Joined = participants}
            For i = 0 To 3
                state.Words(i) = If(i < participants, packet(i), &HFFFFUS)
            Next
            For i = 0 To members.Length - 1
                state.Leads(i) = members(i).masterClock + offsets(i) - target
                state.Waits(i) = Remaining(members(i))
            Next
            Return state
        End Function

        Private Shared Sub CheckGroupState(s As GroupSnapshot, machines As GBACore())
            Dim ok = s.Joined >= 0 AndAlso s.Joined <= machines.Length AndAlso s.Completed >= 0 AndAlso s.Completed < Long.MaxValue \ 4
            Dim pending As Boolean = False
            For i = 0 To machines.Length - 1
                Dim c = machines(i), wait = s.Waits(i)
                Dim busy = c.InMultiplayer() AndAlso (c.IO(&H128) And &H80) <> 0
                ok = ok AndAlso c.masterClock >= 0 AndAlso c.masterClock < Long.MaxValue \ 4 AndAlso
                     s.Leads(i) >= 0 AndAlso s.Leads(i) <= Integer.MaxValue
                If i < s.Joined Then
                    ok = ok AndAlso busy AndAlso Not c.IsStopped AndAlso
                         (wait = NoDeadline OrElse (wait > 0 AndAlso wait <= CLng(Integer.MaxValue) + PacketClocks(0, 3)))
                    pending = pending OrElse wait > 0
                Else
                    ' Un figlio può aver impostato Start senza essere nel pacchetto corrente.
                    ok = ok AndAlso wait = NoDeadline AndAlso (i <> 0 OrElse Not busy)
                End If
            Next
            For i = Math.Clamp(s.Joined, 0, 4) To 3
                ok = ok AndAlso s.Words(i) = &HFFFFUS
            Next
            If Not ok OrElse pending <> (s.Joined > 0) Then Throw New InvalidDataException("Stato del gruppo incompatibile con i registri dei giocatori.")
        End Sub

        Public Sub SaveGroupState(path As String)
            CheckGroup()
            If Not String.Equals(System.IO.Path.GetExtension(path), ".gbagroup", StringComparison.OrdinalIgnoreCase) Then
                Throw New ArgumentException("Usare l'estensione .gbagroup.", NameOf(path))
            End If
            Dim state = SnapshotGroup()
            CheckGroupState(state, members)
            Using stream As New MemoryStream(), writer As New BinaryWriter(stream)
                writer.Write(GroupMagic)
                writer.Write(GroupVersion)
                writer.Write(CByte(members.Length))
                writer.Write(CByte(state.Joined))
                writer.Write(state.Completed)
                For Each value In state.Words
                    writer.Write(value)
                Next
                For seat = 0 To members.Length - 1
                    writer.Write(state.Leads(seat))
                    writer.Write(state.Waits(seat))
                    WriteEndpoint(writer, members(seat))
                Next
                Dim length = CInt(stream.Length)
                If length + DigestSize > GroupFileLimit(members.Length) Then Throw New InvalidDataException("Salvataggio di gruppo troppo grande.")
                writer.Write(SHA256.HashData(stream.GetBuffer().AsSpan(0, length)))
                WriteAtomic(path, stream.ToArray())
            End Using
        End Sub

        Public Sub LoadGroupState(path As String)
            CheckGroup()
            RestoreGroup(ReadBounded(path, GroupFileLimit(members.Length)))
        End Sub

        Private Shared Function DecodeGroup(data As Byte(), live As MultiplayerCable) As GroupSnapshot
            Dim size = data.Length - DigestSize
            If size < GroupMagic.Length + 6 OrElse Not data.Take(GroupMagic.Length).SequenceEqual(GroupMagic) Then
                Throw New InvalidDataException("Non è un salvataggio di gruppo VB-GBA.")
            End If
            If Not SHA256.HashData(data.AsSpan(0, size)).AsSpan().SequenceEqual(data.AsSpan(size)) Then
                Throw New InvalidDataException("Salvataggio di gruppo danneggiato o incompleto.")
            End If
            Using stream As New MemoryStream(data, 0, size, writable:=False), reader As New BinaryReader(stream)
                stream.Position = GroupMagic.Length
                If reader.ReadInt32() <> GroupVersion Then Throw New InvalidDataException("Versione di gruppo non supportata.")
                Dim count = CInt(reader.ReadByte())
                If count < 3 OrElse count > 4 OrElse data.Length > GroupFileLimit(count) Then Throw New InvalidDataException("Gruppo multiplayer non valido.")
                If live IsNot Nothing AndAlso count <> live.members.Length Then Throw New InvalidDataException("Riaprire lo stesso numero di giocatori.")
                Dim state As New GroupSnapshot(count) With {.Joined = reader.ReadByte(), .Completed = reader.ReadInt64()}
                For i = 0 To 3
                    state.Words(i) = reader.ReadUInt16()
                Next
                Dim slots(count - 1) As PreparedSlot
                For i = 0 To count - 1
                    state.Leads(i) = reader.ReadInt64()
                    state.Waits(i) = reader.ReadInt64()
                    slots(i) = ReadEndpoint(reader, If(live Is Nothing, Nothing, live.members(i)))
                Next
                If stream.Position <> size Then Throw New InvalidDataException("Dati inattesi dopo l'ultimo GBA.")
                CheckGroupState(state, slots.Select(Function(s) s.Staged).ToArray())
                state.Slots = slots
                Return state
            End Using
        End Function

        Private Sub RestoreGroup(data As Byte())
            Dim state = DecodeGroup(data, Me)
            ' Solo ora, dopo l'ultimo controllo di ROM/BIOS e calendario, toccare i core vivi.
            FlushCartridgeArchive()
            target = 0
            outstanding = 0
            participants = state.Joined
            exchanges = state.Completed
            Array.Copy(state.Words, packet, 4)
            For i = 0 To members.Length - 1
                Dim c = members(i), slot = state.Slots(i), wait = state.Waits(i)
                c.ApplySlot(slot)
                Array.Copy(slot.Staged.FramePixels, c.FramePixels, c.FramePixels.Length)
                offsets(i) = state.Leads(i) - c.masterClock
                c.multiDue = If(wait = NoDeadline, Long.MaxValue, c.masterClock + wait)
                If wait > 0 Then outstanding = outstanding Or (1 << i)
            Next
            If monitor IsNot Nothing Then monitor.StopOutput()
        End Sub
    End Class
End Class
