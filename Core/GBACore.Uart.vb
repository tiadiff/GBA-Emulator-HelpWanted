Partial Public Class GBACore
    Private uart As UartPort

    Public Enum LocalCableKind
        Multiplayer = 1
        NormalSerial = 2
        Uart = 3
    End Enum

    Private Shared Function UartSelected(rcnt As UShort, control As UShort) As Boolean
        Return (rcnt And &H8000US) = 0 AndAlso (control And &H3000US) = &H3000US
    End Function

    Private Function InUartMode() As Boolean
        Return UartSelected(ReadIO16(&H134), ReadIO16(&H128))
    End Function

    ' Bit time expressed in 1/225 of one ARM clock. All four nominal baud rates
    ' and their half-bit sample points are exact integers in this time base.
    Private Const UartScale As Long = 225
    Private Shared ReadOnly UartPeriods As Integer() = {393216, 98304, 65536, 32768}

    Private NotInheritable Class UartPort
        Public ReadOnly Outgoing As New Queue(Of Byte)(4)
        Public ReadOnly Incoming As New Queue(Of Byte)(4)
        Public Fault As Boolean
        Public TxFrame As UShort
        Public TxIndex, TxLength, TxPeriod As Integer
        Public TxAt As Long = Long.MaxValue
        Public RxPhase As Integer = -1 ' -1 idle; 0 start centre; 1..width data; optional parity; stop
        Public RxWidth, RxParity, RxPeriod As Integer
        Public RxValue As Byte
        Public RxBad As Boolean
        Public RxAt As Long = Long.MaxValue

        Public ReadOnly Property Mark As Boolean
            Get
                Return TxLength = 0 OrElse ((CInt(TxFrame) >> TxIndex) And 1) <> 0
            End Get
        End Property

        Public Sub EndTx()
            TxFrame = 0
            TxIndex = 0
            TxLength = 0
            TxPeriod = 0
            TxAt = Long.MaxValue
        End Sub

        Public Sub EndRx()
            RxPhase = -1
            RxWidth = 0
            RxParity = 0
            RxPeriod = 0
            RxValue = 0
            RxBad = False
            RxAt = Long.MaxValue
        End Sub
    End Class

    Private Function UartFifo() As Boolean
        Return (IO(&H129) And 1) <> 0
    End Function

    Private Function UartTxFull() As Boolean
        If UartFifo() Then Return uart.Outgoing.Count = 4
        Return uart.TxLength <> 0 OrElse uart.Outgoing.Count <> 0
    End Function

    Private Function UartRxRoom() As Boolean
        Return InUartMode() AndAlso Not IsStopped AndAlso (IO(&H129) And 8) <> 0 AndAlso
               uart.Incoming.Count < If(UartFifo(), 4, 1)
    End Function

    Private Function ReadUartControl(consume As Boolean) As UShort
        Dim value = ReadIO16(&H128) And &H7F8FUS
        If UartTxFull() Then value = value Or &H10US
        If uart.Incoming.Count = 0 Then value = value Or &H20US
        If uart.Fault Then value = value Or &H40US
        If consume Then uart.Fault = False
        Return value
    End Function

    Private Function ReadUartData(consume As Boolean) As UShort
        If uart.Incoming.Count = 0 Then Return 0US
        If Not consume Then Return uart.Incoming.Peek()
        Dim value = uart.Incoming.Dequeue()
        multiWire.RefreshUart(Me) ' A newly free receive slot can release a remote CTS wait.
        Return value
    End Function

    Private Sub WriteUartData(value As Byte)
        If IsStopped OrElse UartTxFull() Then Return
        uart.Outgoing.Enqueue(value)
        multiWire.RefreshUart(Me)
    End Sub

    Private Sub UartIrq()
        If (IO(&H129) And &H40) <> 0 Then RequestInterrupt(&H80, masterClock)
    End Sub

    Private Sub WriteUartControl(value As UShort)
        Dim old = If(InUartMode(), ReadIO16(&H128), 0US)
        If ((value Xor old) And &H100US) <> 0 Then
            multiWire.ResetUart(Me) ' Initialise the FIFO sequencer, including any staged register byte.
        Else
            If (old And &H400US) <> 0 AndAlso (value And &H400US) = 0 Then multiWire.AbortUartTx(Me)
            If (value And &H800US) = 0 Then uart.EndRx()
        End If
        StoreSio(&H128, CUShort(value And &H7F8FUS))
        multiWire.RefreshUart(Me)
    End Sub

    Private Shared Function UartParityBit(value As Integer, width As Integer, odd As Boolean) As Integer
        Dim result = If(odd, 1, 0)
        For bit = 0 To width - 1
            result = result Xor ((value >> bit) And 1)
        Next
        Return result
    End Function

    Partial Public NotInheritable Class MultiplayerCable
        Public ReadOnly Property Kind As LocalCableKind

        Public Shared Function ConnectUart(first As GBACore, second As GBACore) As MultiplayerCable
            Return Attach(first, second, LocalCableKind.Uart)
        End Function

        Private Function OtherUart(c As GBACore) As GBACore
            Return If(c Is parentCore, childCore, parentCore)
        End Function

        Friend Function UartPins(c As GBACore) As Integer
            Dim other = OtherUart(c)
            Return If(other.UartRxRoom(), 0, 1) Or If(c.UartRxRoom(), 0, 2) Or
                   If(other.uart.Mark, 4, 0) Or If(c.uart.Mark, 8, 0)
        End Function

        Private Sub EndCharacter(c As GBACore)
            If c.uart.TxLength <> 0 Then OtherUart(c).uart.EndRx()
            c.uart.EndTx()
        End Sub

        Friend Sub AbortUartTx(c As GBACore)
            EndCharacter(c)
            c.uart.Outgoing.Clear()
        End Sub

        Friend Sub SleepUart(c As GBACore)
            ' Release the active character, not the already-completed FIFO bytes.
            EndCharacter(c)
            c.uart.EndRx()
        End Sub

        Friend Sub ResetUart(c As GBACore)
            AbortUartTx(c)
            c.uart.EndRx()
            c.uart.Incoming.Clear()
            c.uart.Fault = False
        End Sub

        Friend Sub RefreshUart(c As GBACore)
            Dim ticks = CommonClock(c Is parentCore, c.masterClock) * UartScale
            TryTransmit(c, OtherUart(c), ticks)
            TryTransmit(OtherUart(c), c, ticks)
        End Sub

        Private Shared Sub StartReceive(c As GBACore, ticks As Long)
            Dim p = c.uart
            If p.RxPhase >= 0 OrElse c.IsStopped OrElse Not c.InUartMode() OrElse (c.IO(&H129) And 8) = 0 Then Return
            Dim ctrl = c.ReadIO16(&H128)
            p.RxWidth = If((ctrl And &H80US) = 0, 7, 8)
            p.RxParity = If((ctrl And &H200US) = 0, 0, If((ctrl And 8US) = 0, 1, 2))
            p.RxPeriod = UartPeriods(ctrl And 3US)
            p.RxPhase = 0
            p.RxAt = ticks + (p.RxPeriod \ 2)
        End Sub

        Private Shared Sub TryTransmit(c As GBACore, peer As GBACore, ticks As Long)
            Dim p = c.uart
            If p.TxLength <> 0 OrElse p.Outgoing.Count = 0 OrElse c.IsStopped OrElse Not c.InUartMode() Then Return
            Dim ctrl = c.ReadIO16(&H128)
            If (ctrl And &H400US) = 0 OrElse ((ctrl And 4US) <> 0 AndAlso Not peer.UartRxRoom()) Then Return
            Dim width = If((ctrl And &H80US) = 0, 7, 8)
            Dim value = CInt(p.Outgoing.Dequeue()) And ((1 << width) - 1)
            Dim frame = value << 1 ' start=space, then data LSB first
            Dim stopIndex = width + 1
            If (ctrl And &H200US) <> 0 Then
                frame = frame Or (UartParityBit(value, width, (ctrl And 8US) <> 0) << stopIndex)
                stopIndex += 1
            End If
            p.TxFrame = CUShort(frame Or (1 << stopIndex))
            p.TxLength = stopIndex + 1
            p.TxIndex = 0
            p.TxPeriod = UartPeriods(ctrl And 3US)
            p.TxAt = ticks + p.TxPeriod
            StartReceive(peer, ticks)
            ' FIFO empty means a real byte moved from the FIFO to the shifter;
            ' idle time alone must never generate a stream of transmit interrupts.
            If c.UartFifo() AndAlso p.Outgoing.Count = 0 Then c.UartIrq()
        End Sub

        Private Shared Sub SampleReceive(c As GBACore, peer As GBACore)
            Dim p = c.uart, mark = peer.uart.Mark
            Select Case p.RxPhase
                Case 0
                    If mark Then
                        p.EndRx() ' start pulse shorter than half a receive bit
                        Return
                    End If
                Case 1 To p.RxWidth
                    If mark Then p.RxValue = p.RxValue Or CByte(1 << (p.RxPhase - 1))
                Case Else
                    If p.RxParity <> 0 AndAlso p.RxPhase = p.RxWidth + 1 Then
                        p.RxBad = If(mark, 1, 0) <> UartParityBit(p.RxValue, p.RxWidth, p.RxParity = 2)
                    Else
                        Dim capacity = If(c.UartFifo(), 4, 1)
                        If Not mark OrElse p.RxBad OrElse p.Incoming.Count >= capacity Then
                            p.Fault = True
                            c.UartIrq()
                        Else
                            p.Incoming.Enqueue(p.RxValue)
                            If p.Incoming.Count = capacity Then c.UartIrq()
                        End If
                        p.EndRx()
                        Return
                    End If
            End Select
            p.RxPhase += 1
            p.RxAt += p.RxPeriod
        End Sub

        Private Sub TransmitEdge(c As GBACore, peer As GBACore, ticks As Long)
            Dim p = c.uart, wasHigh = p.Mark
            p.TxIndex += 1
            If p.TxIndex = p.TxLength Then
                p.EndTx()
                exchanges += 1 ' Completed characters on the wire, not necessarily accepted by the receiver.
                If Not c.UartFifo() Then c.UartIrq()
            Else
                If wasHigh AndAlso Not p.Mark Then StartReceive(peer, ticks)
                p.TxAt += p.TxPeriod
            End If
        End Sub

        Private Function UartNextTick() As Long
            Dim a = parentCore.uart, b = childCore.uart
            Return Math.Min(Math.Min(a.TxAt, a.RxAt), Math.Min(b.TxAt, b.RxAt))
        End Function

        Private Function UartDeadline() As Long
            Dim ticks = UartNextTick()
            Return If(ticks = Long.MaxValue, ticks, (ticks + UartScale - 1) \ UartScale)
        End Function

        Private Sub UartEvent()
            Dim ticks = UartNextTick(), a = parentCore.uart, b = childCore.uart
            ' For coincident (mismatched-rate) edges sample the old line before advancing TX.
            If a.RxAt = ticks Then SampleReceive(parentCore, childCore)
            If b.RxAt = ticks Then SampleReceive(childCore, parentCore)
            If a.TxAt = ticks Then TransmitEdge(parentCore, childCore, ticks)
            If b.TxAt = ticks Then TransmitEdge(childCore, parentCore, ticks)
            TryTransmit(parentCore, childCore, ticks)
            TryTransmit(childCore, parentCore, ticks)
        End Sub
    End Class
End Class
