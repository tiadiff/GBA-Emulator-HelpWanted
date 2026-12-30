Partial Public Class GBACore
    Private multiWire As MultiplayerCable
    Private multiDue As Long = Long.MaxValue

    Private Shared Function MultiSelected(rcnt As UShort, control As UShort) As Boolean
        Return (rcnt And &H8000US) = 0 AndAlso (control And &H3000US) = &H2000US
    End Function

    Private Function InMultiplayer() As Boolean
        Return MultiSelected(ReadIO16(&H134), ReadIO16(&H128))
    End Function

    Private Sub StoreSio(offset As Integer, value As UShort)
        IO(offset) = CByte(value And 255US)
        IO(offset + 1) = CByte(value >> 8)
    End Sub

    Private Sub ClearMultiWords()
        For offset = &H120 To &H126 Step 2
            StoreSio(offset, &HFFFFUS)
        Next
    End Sub

    Private Sub SerialModeChanged(wasMulti As Boolean)
        If wasMulti = InMultiplayer() Then Return
        If wasMulti AndAlso multiWire IsNot Nothing AndAlso multiWire.Kind = LocalCableKind.Multiplayer Then multiWire.CancelTransfer()
        multiDue = Long.MaxValue
        ' Fuori da MULTI il nuovo SIOCNT appartiene a un altro modo.
        If InMultiplayer() Then
            StoreSio(&H128, CUShort(ReadIO16(&H128) And &H7F03US))
            ClearMultiWords()
        End If
    End Sub

    Private Function ReadMultiControl() As UShort
        Dim value = ReadIO16(&H128)
        If HasNormalLead() AndAlso InNormalMode() Then
            Return CUShort((value And &H5F8BUS) Or If(multiWire.NormalInput(Me), 4US, 0US))
        End If
        If Not InMultiplayer() Then Return value
        value = value And &H7FF3US ' SI/SD sono ingressi, non latch di scrittura.
        If multiWire Is Nothing OrElse Not multiWire.IsParent(Me) Then value = value Or 4US
        If multiWire IsNot Nothing AndAlso multiWire.Ready Then value = value Or 8US
        Return value
    End Function

    Private Sub WriteSioControl(value As UShort, Optional strobeStart As Boolean = True)
        Dim old = ReadIO16(&H128), wasMulti = InMultiplayer()
        If uart IsNot Nothing Then
            If UartSelected(ReadIO16(&H134), value) Then
                WriteUartControl(value)
                Return
            End If
            If InUartMode() Then multiWire.ResetUart(Me)
        End If
        If HasNormalLead() Then
            If NormalSelected(ReadIO16(&H134), value) Then
                WriteNormalControl(value, strobeStart)
                Return
            End If
            If InNormalMode() Then multiWire.AbortNormal(Me)
        End If
        Dim newMulti = MultiSelected(ReadIO16(&H134), value)
        If Not newMulti Then
            StoreSio(&H128, value)
            SerialModeChanged(wasMulti)
            Return
        End If
        Dim status = If(wasMulti, CUShort(old And &HF0US), CUShort(0))
        StoreSio(&H128, CUShort((value And &H7F03US) Or status))
        SerialModeChanged(wasMulti)
        If Not strobeStart OrElse (value And &H80US) = 0 OrElse (ReadIO16(&H128) And &H80US) <> 0 Then Return
        If multiWire IsNot Nothing AndAlso multiWire.IsParent(Me) Then
            multiWire.StartTransfer()
        Else
            ' Il figlio può armarsi, ma NON avvia il clock. Il bit resta alto
            ' fino alla risposta del genitore (riscontro hardware mGBA #3110).
            IO(&H128) = IO(&H128) Or CByte(&H80)
        End If
    End Sub

    Private Sub CheckPairAccess(Optional allowJoySlot As Boolean = False)
        If joyHost IsNot Nothing AndAlso Not allowJoySlot Then Throw New InvalidOperationException("Scollegare l'host JoyBus prima di riavviare o cambiare cartuccia/BIOS.")
        If multiWire IsNot Nothing Then Throw New InvalidOperationException("Scollegare la coppia multiplayer prima di usare uno slot, riavviare o cambiare cartuccia/BIOS.")
    End Sub

    ' Due endpoint locali, stesso thread. Il collegamento possiede l'evento
    ' condiviso; nessun thread di rete, ROM riconosciuta per nome o scambio
    ' artificiale di tasti. Per giocare usare Advance, non un frame per volta su ciascun core.
    Partial Public NotInheritable Class MultiplayerCable
        Implements IDisposable
        Private parentCore As GBACore, childCore As GBACore
        Private parentOffset, childOffset, target As Long
        Private active, withChild, parentDone, childDone As Boolean
        Private firstWord, secondWord As UShort
        Private exchanges As Long
        Private monitor As LocalLinkAudio
        Private inAdvance As Boolean
        ' Durate di riferimento mGBA per uno/due partecipanti, in clock ARM.
        ' Includono framing e timeout; non sono nuove misure su console fisica.
        Private Shared ReadOnly AloneClocks As Integer() = {31976, 8378, 5750, 3140}
        Private Shared ReadOnly PairClocks As Integer() = {63427, 16241, 10998, 5755}

        Private Sub New(a As GBACore, b As GBACore, kind As LocalCableKind)
            Me.Kind = kind
            If kind = LocalCableKind.Uart Then
                For Each c In {a, b}
                    c.uart = New UartPort()
                    If c.InUartMode() Then c.StoreSio(&H128, CUShort(c.ReadIO16(&H128) And &H7F8FUS))
                Next
            End If
            parentCore = a
            childCore = b
            parentOffset = -a.TotalCycles
            childOffset = -b.TotalCycles
            a.multiWire = Me
            b.multiWire = Me
        End Sub

        Public Shared Function Connect(parent As GBACore, child As GBACore) As MultiplayerCable
            Return Attach(parent, child, LocalCableKind.Multiplayer)
        End Function

        Private Shared Function Attach(parent As GBACore, child As GBACore, kind As LocalCableKind) As MultiplayerCable
            ArgumentNullException.ThrowIfNull(parent)
            ArgumentNullException.ThrowIfNull(child)
            If parent Is child Then Throw New ArgumentException("Servono due core distinti.")
            For Each machine In {parent, child}
                If machine.gpioWire IsNot Nothing OrElse machine.multiWire IsNot Nothing OrElse machine.joyHost IsNot Nothing Then
                    Throw New InvalidOperationException("Porta link già occupata.")
                End If
            Next
            ' Un vecchio start su un'unità prima scollegata non deve bloccare il genitore.
            If kind = LocalCableKind.NormalSerial Then
                For Each endpoint In {parent, child}
                    If endpoint.InNormalMode() Then endpoint.StoreSio(&H128, CUShort(endpoint.ReadIO16(&H128) And &H5F0BUS))
                Next
            ElseIf kind = LocalCableKind.Multiplayer AndAlso parent.InMultiplayer() Then
                parent.IO(&H128) = parent.IO(&H128) And CByte(&H0F)
            End If
            Return New MultiplayerCable(parent, child, kind)
        End Function

        Friend Function IsParent(endpoint As GBACore) As Boolean
            Return Kind = LocalCableKind.Multiplayer AndAlso endpoint Is parentCore
        End Function

        Public ReadOnly Property Ready As Boolean
            Get
                If parentCore Is Nothing OrElse parentCore.IsStopped OrElse childCore.IsStopped Then Return False
                If Kind = LocalCableKind.Uart Then Return parentCore.InUartMode() AndAlso childCore.InUartMode()
                If IsNormalCable Then
                    Return parentCore.InNormalMode() AndAlso childCore.InNormalMode() AndAlso
                           ((parentCore.IO(&H128) Xor childCore.IO(&H128)) And 1) <> 0
                End If
                Return parentCore.InMultiplayer() AndAlso childCore.InMultiplayer()
            End Get
        End Property

        Friend ReadOnly Property TransferActive As Boolean
            Get
                Return active
            End Get
        End Property

        Public ReadOnly Property CompletedTransfers As Long
            Get
                Return exchanges
            End Get
        End Property

        Private Shared Sub Arm(c As GBACore, deadline As Long)
            c.ClearMultiWords()
            c.IO(&H128) = (c.IO(&H128) And CByte(&H33)) Or CByte(&H80)
            c.multiDue = Math.Max(c.masterClock + 1, deadline)
        End Sub

        Friend Sub StartTransfer()
            If active OrElse parentCore.IsStopped Then Return
            active = True
            withChild = Ready
            parentDone = False
            childDone = Not withChild
            firstWord = parentCore.ReadIO16(&H12A)
            secondWord = If(withChild, childCore.ReadIO16(&H12A), &HFFFFUS)
            Dim rate = CInt(parentCore.IO(&H128) And 3)
            Dim clocks = If(withChild, PairClocks(rate), AloneClocks(rate))
            Dim finish = parentCore.masterClock + parentOffset + clocks
            Arm(parentCore, finish - parentOffset)
            If withChild Then Arm(childCore, finish - childOffset)
        End Sub

        Friend Sub Reached(endpoint As GBACore)
            endpoint.multiDue = Long.MaxValue
            If Not active Then Return
            If endpoint Is parentCore Then parentDone = True Else childDone = True
            If Not parentDone OrElse Not childDone Then Return
            active = False
            Finish(parentCore, 0)
            If withChild Then Finish(childCore, 1)
            exchanges += 1
        End Sub

        Private Sub Finish(c As GBACore, id As Integer)
            c.StoreSio(&H120, firstWord)
            c.StoreSio(&H122, secondWord)
            c.StoreSio(&H124, &HFFFFUS)
            c.StoreSio(&H126, &HFFFFUS)
            c.IO(&H128) = (c.IO(&H128) And CByte(&H03)) Or CByte(id << 4)
            If (c.IO(&H129) And &H40) <> 0 Then c.RequestInterrupt(&H80, c.masterClock)
        End Sub

        Friend Sub CancelTransfer()
            If parentCore Is Nothing Then Return
            For Each c In {parentCore, childCore}
                c.multiDue = Long.MaxValue
                If c.InMultiplayer() AndAlso (c.IO(&H128) And &H80) <> 0 Then
                    c.IO(&H128) = (c.IO(&H128) And CByte(&H3F)) Or CByte(&H40)
                End If
            Next
            active = False
        End Sub

        ' Tempo comune conservato tra chiamate. Un'istruzione o un DMA restano
        ' indivisibili; durante HALT i salti sono brevi e rispettano il termine
        ' seriale. In STOP avanza solo la posizione del peer sul calendario host.
        Public Function Advance(clocks As Integer, Optional draw As Boolean = False) As Integer
            CheckBoundary()
            inAdvance = True
            Try
                Dim frames = AdvancePair(clocks, draw)
                If monitor IsNot Nothing Then monitor.Commit(target)
                Return frames
            Finally
                inAdvance = False
            End Try
        End Function

        Private Sub CheckBoundary()
            If parentCore Is Nothing Then Throw New ObjectDisposedException(NameOf(MultiplayerCable))
            If inAdvance Then Throw New InvalidOperationException("Attendere il termine del passo della coppia.")
        End Sub

        Private Function AdvancePair(clocks As Integer, draw As Boolean) As Integer
            If clocks < 0 OrElse clocks > 280896 Then Throw New ArgumentOutOfRangeException(NameOf(clocks))
            target += clocks
            Dim frames As Integer = 0
            While True
                Dim a = parentCore.masterClock + parentOffset, b = childCore.masterClock + childOffset
                Dim common = Math.Min(a, b)
                Dim due = If(Kind = LocalCableKind.Uart, UartDeadline(), normalNext)
                If due <> Long.MaxValue AndAlso due <= Math.Min(common, target) Then
                    If Kind = LocalCableKind.Uart Then
                        UartEvent()
                    Else
                        NormalEdge()
                    End If
                    Continue While
                End If
                If common >= target Then Exit While
                Dim left = a <= b
                Dim c = If(left, parentCore, childCore)
                If Not c.IsRunning OrElse c.DebuggerPaused Then Throw New InvalidOperationException("Un endpoint non è in esecuzione.")
                Dim remaining = CInt(Math.Min(target, due) - common)
                If c.IsStopped AndAlso Not c.StopWakePending Then
                    If left Then parentOffset += remaining Else childOffset += remaining
                ElseIf c.StepCycle(True, Math.Min(64, remaining)) Then
                    frames = frames Or If(left, 1, 2)
                    If draw Then c.RenderFrame()
                End If
            End While
            Return frames
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            If parentCore Is Nothing Then Return
            CheckBoundary()
            If monitor IsNot Nothing Then monitor.Dispose()
            If Kind = LocalCableKind.Uart Then
                ResetUart(parentCore)
                ResetUart(childCore)
                parentCore.uart = Nothing
                childCore.uart = Nothing
            ElseIf IsNormalCable Then
                AbortNormal(parentCore)
                AbortNormal(childCore)
            Else
                CancelTransfer()
            End If
            parentCore.multiWire = Nothing
            childCore.multiWire = Nothing
            parentCore = Nothing
            childCore = Nothing
        End Sub
    End Class
End Class
