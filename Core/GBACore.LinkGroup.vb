Partial Public Class GBACore
    Partial Public NotInheritable Class MultiplayerCable
        Private ReadOnly members As GBACore()
        Private ReadOnly offsets As Long()
        Private participants, outstanding As Integer
        Private ReadOnly packet(3) As UShort

        ' Clock del modello a pacchetto: indice [baud, numero partecipanti - 1].
        ' Riferimento mGBA (sio.c); non sono nuove misure su console fisiche.
        Private Shared ReadOnly PacketClocks(,) As Integer = {
            {31976, 63427, 94884, 125829},
            {8378, 16241, 24104, 31457},
            {5750, 10998, 16241, 20972},
            {3140, 5755, 8376, 10486}
        }

        Public Shared Function ConnectGroup(ParamArray machines As GBACore()) As MultiplayerCable
            ArgumentNullException.ThrowIfNull(machines)
            If machines.Length < 3 OrElse machines.Length > 4 Then Throw New ArgumentException("Il gruppo richiede tre o quattro GBA.", NameOf(machines))
            Return Attach(DirectCast(machines.Clone(), GBACore()), LocalCableKind.Multiplayer)
        End Function

        Public ReadOnly Property PlayerCount As Integer
            Get
                Return members.Length
            End Get
        End Property

        Private Function AvailablePrefix() As Integer
            Dim count As Integer = 0
            For Each c In members
                If Not c.InMultiplayer() OrElse c.IsStopped Then Exit For
                count += 1
            Next
            Return count
        End Function

        Friend Sub StartTransfer()
            If participants <> 0 OrElse parentCore.IsStopped Then Return
            participants = AvailablePrefix()
            If participants = 0 Then Return
            outstanding = (1 << participants) - 1
            Dim rate = CInt(parentCore.IO(&H128) And 3)
            Dim finish = parentCore.masterClock + offsets(0) + PacketClocks(rate, participants - 1)
            Array.Fill(packet, &HFFFFUS)
            For id = 0 To participants - 1
                Dim c = members(id)
                packet(id) = c.ReadIO16(&H12A)
                c.ClearMultiWords()
                c.IO(&H128) = (c.IO(&H128) And CByte(&H33)) Or CByte(&H80)
                c.multiDue = Math.Max(c.masterClock + 1, finish - offsets(id))
            Next
        End Sub

        Friend Sub Reached(endpoint As GBACore)
            endpoint.multiDue = Long.MaxValue
            Dim id = Array.IndexOf(members, endpoint)
            If id < 0 OrElse id >= participants Then Return
            outstanding = outstanding And Not (1 << id)
            If outstanding <> 0 Then Return
            For seat = 0 To participants - 1
                Dim c = members(seat)
                For word = 0 To 3
                    c.StoreSio(&H120 + word * 2, packet(word))
                Next
                c.IO(&H128) = (c.IO(&H128) And CByte(3)) Or CByte(seat << 4)
                If (c.IO(&H129) And &H40) <> 0 Then c.RequestInterrupt(&H80, c.masterClock)
            Next
            participants = 0
            exchanges += 1
        End Sub

        Private Shared Sub DropStart(c As GBACore)
            c.multiDue = Long.MaxValue
            If c.InMultiplayer() AndAlso (c.IO(&H128) And &H80) <> 0 Then
                c.IO(&H128) = (c.IO(&H128) And CByte(&H3F)) Or CByte(&H40)
            End If
        End Sub

        Friend Sub EndpointLeft(endpoint As GBACore)
            Dim seat = Array.IndexOf(members, endpoint)
            If seat < 0 Then Return
            If seat < participants Then
                For id = 0 To participants - 1
                    DropStart(members(id))
                Next
                participants = 0
                outstanding = 0
            Else
                ' Un giocatore estraneo al pacchetto già partito non può interromperlo.
                DropStart(endpoint)
            End If
        End Sub

        Private Sub CancelTransfer()
            For Each c In members
                DropStart(c)
            Next
            participants = 0
            outstanding = 0
        End Sub

        Private Function AdvanceGroup(clocks As Integer, draw As Boolean) As Integer
            target += clocks
            Dim frames As Integer = 0
            While True
                Dim seat As Integer = 0, earliest = members(0).masterClock + offsets(0)
                For i = 1 To members.Length - 1
                    Dim at = members(i).masterClock + offsets(i)
                    If at < earliest Then
                        earliest = at
                        seat = i
                    End If
                Next
                If earliest >= target Then Return frames
                Dim c = members(seat)
                If Not c.IsRunning OrElse c.DebuggerPaused Then Throw New InvalidOperationException($"P{seat + 1} non è in esecuzione.")
                Dim remaining = CInt(target - earliest)
                If c.IsStopped AndAlso Not c.StopWakePending Then
                    offsets(seat) += remaining
                ElseIf c.StepCycle(True, Math.Min(64, remaining)) Then
                    frames = frames Or (1 << seat)
                    If draw Then c.RenderFrame()
                End If
            End While
            Return frames
        End Function
    End Class
End Class
