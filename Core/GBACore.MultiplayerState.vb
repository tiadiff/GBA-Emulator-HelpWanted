Imports System.IO
Imports System.Security.Cryptography

Partial Public Class GBACore
    Private Shared ReadOnly PairMagic As Byte() = Text.Encoding.ASCII.GetBytes("VBGAPAIR")

    Partial Public NotInheritable Class MultiplayerCable
        Private Const PairVersion As Integer = 1 ' Identico formato per il cavo multiplayer.
        Private Const NormalPairVersion As Integer = 2 ' Due shift register e fase del clock.
        Private Const UartPairVersion As Integer = 3
        Private Const FrameBytes As Integer = 240 * 160 * 4
        ' Due slot ordinari, i due ultimi frame e un piccolo header a lunghezza fissa.
        Private Const MaxPairBytes As Integer = 2 * (MaxSlotBytes + FrameBytes) + 256
        Private Const NoDeadline As Long = -1
        Private Enum PairParticipants As Byte
            Idle = 0
            ParentOnly = 1
            Both = 2
        End Enum

        Private Structure WireState
            Public Phase As PairParticipants
            Public Count, LeadA, LeadB, WaitA, WaitB As Long
            Public WordA, WordB As UShort
        End Structure

        Private Shared Function Remaining(c As GBACore) As Long
            Return If(c.multiDue = Long.MaxValue, NoDeadline, c.multiDue - c.masterClock)
        End Function

        Private Function Snapshot() As WireState
            Return New WireState With {
                .Count = exchanges, .Phase = CType(participants, PairParticipants),
                .LeadA = (parentCore.masterClock + offsets(0)) - target, .LeadB = (childCore.masterClock + offsets(1)) - target,
                .WaitA = Remaining(parentCore), .WaitB = Remaining(childCore),
                .WordA = If(participants <> 0, packet(0), 0US), .WordB = If(participants <> 0, packet(1), 0US)
            }
        End Function

        Private Shared Sub CheckSchedule(s As WireState, a As GBACore, b As GBACore, nonMultiplayer As Boolean)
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
                ok = ok AndAlso (wait = NoDeadline OrElse (wait > 0 AndAlso wait <= CLng(Integer.MaxValue) + PacketClocks(0, 1)))
            Next
            Select Case s.Phase
                Case PairParticipants.Idle
                    ' Un figlio armato può essere busy senza che esista alcuna scadenza.
                    ok = ok AndAlso (nonMultiplayer OrElse Not parentBusy) AndAlso s.WaitA = NoDeadline AndAlso s.WaitB = NoDeadline AndAlso
                         s.WordA = 0 AndAlso s.WordB = 0
                Case PairParticipants.ParentOnly
                    ok = ok AndAlso parentBusy AndAlso Not a.IsStopped AndAlso s.WaitA > 0 AndAlso
                         s.WaitB = NoDeadline AndAlso s.WordB = &HFFFFUS
                Case PairParticipants.Both
                    ok = ok AndAlso parentBusy AndAlso childBusy AndAlso Not a.IsStopped AndAlso Not b.IsStopped AndAlso
                         (s.WaitA > 0 OrElse s.WaitB > 0)
                Case Else
                    ok = False
            End Select
            If nonMultiplayer AndAlso s.Phase <> PairParticipants.Idle Then ok = False
            If Not ok Then Throw New InvalidDataException("Stato del cavo incompatibile con i due GBA.")
        End Sub

        Private Structure NormalState
            Public Driver, Half, Flags, BitsA, BitsB As Byte
            Public EdgeIn As Long ' Offset sul calendario comune, non sul clock di uno solo dei GBA.
        End Structure

        Private Function SnapshotNormal() As NormalState
            Return New NormalState With {
                .Driver = CByte(If(normalDriver Is Nothing, 0, If(normalDriver Is parentCore, 1, 2))),
                .Half = CByte(halfPeriod), .BitsA = CByte(parentCore.normalBits), .BitsB = CByte(childCore.normalBits),
                .Flags = CByte(If(clockLow, 1, 0) Or If(parentCore.normalOut, 2, 0) Or If(childCore.normalOut, 4, 0) Or
                               If(parentCore.normalLaunched, 8, 0) Or If(childCore.normalLaunched, 16, 0)),
                .EdgeIn = If(normalDriver Is Nothing, NoDeadline, normalNext - target)
            }
        End Function

        Private Shared Sub CheckNormal(n As NormalState, w As WireState, a As GBACore, b As GBACore)
            Dim low = (n.Flags And 1) <> 0
            Dim ok = n.Driver <= 2 AndAlso n.Flags <= 31
            For i = 0 To 1
                Dim c = If(i = 0, a, b), bits = If(i = 0, n.BitsA, n.BitsB)
                Dim started = c.InNormalMode() AndAlso (c.IO(&H128) And &H80) <> 0
                Dim launched = (CInt(n.Flags) And (8 << i)) <> 0
                Dim so = (CInt(n.Flags) And (2 << i)) <> 0
                ok = ok AndAlso (started = (bits <> 0)) AndAlso bits <= c.NormalWidth()
                If bits = 0 Then
                    ok = ok AndAlso Not launched AndAlso Not so AndAlso n.Driver <> i + 1
                Else
                    ok = ok AndAlso Not c.IsStopped AndAlso (Not launched OrElse low) AndAlso
                         (((c.IO(&H128) And 1) <> 0) = (n.Driver = i + 1))
                    If n.Driver = i + 1 Then ok = ok AndAlso (launched = low)
                End If
            Next
            If n.Driver = 0 Then
                ok = ok AndAlso Not low AndAlso n.Half = 0 AndAlso n.EdgeIn = NoDeadline
            Else
                Dim lead = If(n.Driver = 1, w.LeadA, w.LeadB)
                ok = ok AndAlso (n.Half = 4 OrElse n.Half = 32) AndAlso n.EdgeIn > 0 AndAlso n.EdgeIn <= lead + n.Half
            End If
            If Not ok Then Throw New InvalidDataException("Fase seriale incompatibile con i registri dei due GBA.")
        End Sub

        Private Shared Sub WriteNormalState(writer As BinaryWriter, n As NormalState)
            writer.Write(n.Driver)
            writer.Write(n.Half)
            writer.Write(n.Flags)
            writer.Write(n.BitsA)
            writer.Write(n.BitsB)
            writer.Write(n.EdgeIn)
        End Sub

        Private Shared Function ReadNormalState(reader As BinaryReader) As NormalState
            Return New NormalState With {
                .Driver = reader.ReadByte(), .Half = reader.ReadByte(), .Flags = reader.ReadByte(),
                .BitsA = reader.ReadByte(), .BitsB = reader.ReadByte(), .EdgeIn = reader.ReadInt64()
            }
        End Function

        Private Sub RestoreNormal(n As NormalState)
            normalDriver = If(n.Driver = 0, Nothing, If(n.Driver = 1, parentCore, childCore))
            normalNext = If(n.Driver = 0, Long.MaxValue, n.EdgeIn) ' Il nuovo target è zero.
            halfPeriod = n.Half
            clockLow = (n.Flags And 1) <> 0
            parentCore.normalBits = n.BitsA
            childCore.normalBits = n.BitsB
            parentCore.normalOut = (n.Flags And 2) <> 0
            childCore.normalOut = (n.Flags And 4) <> 0
            parentCore.normalLaunched = (n.Flags And 8) <> 0
            childCore.normalLaunched = (n.Flags And 16) <> 0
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
                .Phase = CType(reader.ReadByte(), PairParticipants), .Count = reader.ReadInt64(),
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
                Throw New InvalidDataException("Lunghezza dello slot multiplayer non valida.")
            End If
            Dim slot = PrepareSlot(reader.ReadBytes(length), c, embedded:=True)
            If Not slot.Staged.IsStopped Then
                Dim state As New StateStream(reader)
                state.Block(slot.Staged.FramePixels)
            End If
            Return slot
        End Function

        ' Chiamare fra due Advance, sul thread che possiede la coppia.
        Public Sub SavePairState(path As String)
            CheckBoundary()
            If members.Length <> 2 Then Throw New InvalidOperationException("Usare il salvataggio di gruppo per questi giocatori.")
            If Not String.Equals(System.IO.Path.GetExtension(path), ".gbalink", StringComparison.OrdinalIgnoreCase) Then
                Throw New ArgumentException("Usare un file di coppia con estensione .gbalink.", NameOf(path))
            End If
            Dim wire = Snapshot()
            CheckSchedule(wire, parentCore, childCore, Kind <> LocalCableKind.Multiplayer)
            If Kind = LocalCableKind.Uart Then
                Dim lead = Math.Max(wire.LeadA, wire.LeadB)
                CheckUartPort(parentCore, parentCore.uart, target * UartScale, lead)
                CheckUartPort(childCore, childCore.uart, target * UartScale, lead)
            End If
            Dim serial As NormalState
            If IsNormalCable Then
                serial = SnapshotNormal()
                CheckNormal(serial, wire, parentCore, childCore)
            End If
            Using stream As New MemoryStream(), writer As New BinaryWriter(stream)
                writer.Write(PairMagic)
                writer.Write(CInt(Kind))
                WriteWire(writer, wire)
                If IsNormalCable Then WriteNormalState(writer, serial)
                If Kind = LocalCableKind.Uart Then
                    WriteUartPort(writer, parentCore.uart, target * UartScale)
                    WriteUartPort(writer, childCore.uart, target * UartScale)
                End If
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
            If members.Length <> 2 Then Throw New InvalidOperationException("Usare il salvataggio di gruppo per questi giocatori.")
            RestorePair(ReadBounded(path, MaxPairBytes))
        End Sub

        Private NotInheritable Class PairSnapshot
            Public Kind As LocalCableKind
            Public Wire As WireState
            Public Serial As NormalState
            Public PortA, PortB As UartPort
            Public A, B As PreparedSlot
        End Class

        ' L'anteprima usa lo stesso decodificatore di F9, compresi i controlli
        ' sulle FIFO variabili, i due schermi e le scadenze del cavo.
        Private Shared Function DecodePair(data As Byte(), live As MultiplayerCable) As PairSnapshot
            Dim size = data.Length - DigestSize
            If size < PairMagic.Length + 4 OrElse Not data.Take(PairMagic.Length).SequenceEqual(PairMagic) Then
                Throw New InvalidDataException("Non è un salvataggio di coppia VB-GBA.")
            End If
            If Not SHA256.HashData(data.AsSpan(0, size)).AsSpan().SequenceEqual(data.AsSpan(size)) Then
                Throw New InvalidDataException("Salvataggio di coppia danneggiato o incompleto.")
            End If
            Using stream As New MemoryStream(data, 0, size, writable:=False), reader As New BinaryReader(stream)
                stream.Position = PairMagic.Length
                Dim version = reader.ReadInt32()
                If version < PairVersion OrElse version > UartPairVersion Then Throw New InvalidDataException("Versione del salvataggio di coppia non supportata.")
                Dim kind = CType(version, LocalCableKind)
                If live IsNot Nothing AndAlso kind <> live.Kind Then Throw New InvalidDataException("Riaprire la coppia con lo stesso tipo di cavo.")
                Dim wire = ReadWire(reader)
                Dim serial As NormalState
                If kind = LocalCableKind.NormalSerial Then serial = ReadNormalState(reader)
                Dim uA As UartPort = Nothing, uB As UartPort = Nothing
                If kind = LocalCableKind.Uart Then
                    uA = ReadUartPort(reader)
                    uB = ReadUartPort(reader)
                End If
                Dim a = ReadEndpoint(reader, live?.parentCore)
                Dim b = ReadEndpoint(reader, live?.childCore)
                If stream.Position <> size Then Throw New InvalidDataException("Dati inattesi dopo il secondo GBA.")
                CheckSchedule(wire, a.Staged, b.Staged, kind <> LocalCableKind.Multiplayer)
                If kind = LocalCableKind.Uart Then
                    Dim lead = Math.Max(wire.LeadA, wire.LeadB)
                    CheckUartPort(a.Staged, uA, 0, lead)
                    CheckUartPort(b.Staged, uB, 0, lead)
                End If
                If kind = LocalCableKind.NormalSerial Then CheckNormal(serial, wire, a.Staged, b.Staged)
                Return New PairSnapshot With {
                    .Kind = kind, .Wire = wire, .Serial = serial, .PortA = uA, .PortB = uB, .A = a, .B = b
                }
            End Using
        End Function

        Private Sub RestorePair(data As Byte())
            Dim snapshot = DecodePair(data, Me)
            Dim a = snapshot.A, b = snapshot.B, wire = snapshot.Wire
            ' Nessun endpoint vivo è stato toccato prima della verifica completa.
            FlushCartridgeArchive() ' Prima di scartare la timeline, conservare le ultime scritture del gioco.
            parentCore.ApplySlot(a)
            childCore.ApplySlot(b)
            Array.Copy(a.Staged.FramePixels, parentCore.FramePixels, parentCore.FramePixels.Length)
            Array.Copy(b.Staged.FramePixels, childCore.FramePixels, childCore.FramePixels.Length)
            ' Rioriginare il calendario comune mantiene gli anticipi delle istruzioni
            ' indivisibili e il disaccoppiamento di un core fermo in STOP.
            target = 0
            offsets(0) = wire.LeadA - parentCore.masterClock
            offsets(1) = wire.LeadB - childCore.masterClock
            parentCore.multiDue = If(wire.WaitA = NoDeadline, Long.MaxValue, parentCore.masterClock + wire.WaitA)
            childCore.multiDue = If(wire.WaitB = NoDeadline, Long.MaxValue, childCore.masterClock + wire.WaitB)
            participants = CInt(wire.Phase)
            outstanding = If(wire.WaitA > 0, 1, 0) Or If(wire.WaitB > 0, 2, 0)
            Array.Fill(packet, &HFFFFUS)
            packet(0) = wire.WordA
            packet(1) = wire.WordB
            exchanges = wire.Count
            If IsNormalCable Then RestoreNormal(snapshot.Serial)
            If Kind = LocalCableKind.Uart Then
                parentCore.uart = snapshot.PortA
                childCore.uart = snapshot.PortB
            End If
            ' I campioni già presentati al PC non fanno parte del checkpoint.
            If monitor IsNot Nothing Then monitor.StopOutput()
        End Sub
    End Class
End Class
