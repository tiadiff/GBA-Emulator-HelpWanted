Partial Public Class GBACore
    Private Shared ReadOnly TimerDivisor As Integer() = {1, 64, 256, 1024}
    Private pendingTimers As Integer
    Private pendingTimerValue(7) As UShort

    ' TMxD e TMxCNT vengono acquisiti sul clock successivo alla scrittura.
    ' Una word aggiorna entrambi: il nuovo reload è già visibile al fronte di enable.
    Private Sub QueueTimerWrite(offset As Integer, value As UShort)
        Dim reg = (offset - &H100) \ 2
        pendingTimerValue(reg) = value
        pendingTimers = pendingTimers Or (1 << reg)
    End Sub

    Private Sub ApplyTimerWrites()
        For i As Integer = 0 To 3
            Dim bits = (pendingTimers >> (2 * i)) And 3
            If (bits And 1) <> 0 Then TM_Reload(i) = pendingTimerValue(2 * i)
            If (bits And 2) <> 0 Then
                Dim previous = TM_Control(i)
                Dim value = pendingTimerValue(2 * i + 1)
                TM_Control(i) = value And If(i = 0, &HC3US, &HC7US)
                If (previous And &H80) = 0 AndAlso (value And &H80) <> 0 Then
                    TM_Counter(i) = TM_Reload(i)
                    TM_Ticks(i) = -1 ' Primo ciclo riservato al caricamento del contatore
                End If
            End If
        Next
        pendingTimers = 0
    End Sub

    Private Sub TickTimers(clocks As Integer)
        If pendingTimers <> 0 Then
            clocks -= 1
            TickRunningTimers(1, masterClock - clocks)
            ApplyTimerWrites()
        End If
        If clocks > 0 Then TickRunningTimers(clocks, masterClock)
    End Sub

    Private Sub TickRunningTimers(clocks As Integer, now As Long)
        For i As Integer = 0 To 3
            Dim ctrl = TM_Control(i)
            If (ctrl And &H84) <> &H80 Then Continue For
            Dim active = clocks
            If TM_Ticks(i) < 0 Then
                active += TM_Ticks(i)
                TM_Ticks(i) = Math.Min(0, active)
                If active <= 0 Then Continue For
            End If

            ' I divisori sono liberi e condividono la fase dell'orologio di sistema.
            Dim divisor = TimerDivisor(ctrl And 3)
            Dim phase = CInt(now And (divisor - 1))
            Dim ticks = (active + divisor - 1 - phase) \ divisor
            If ticks = 0 Then Continue For
            Dim counter As Integer = TM_Counter(i)
            While counter + ticks >= &H10000
                ticks -= &H10000 - counter
                TimerOverflow(i, now - phase - ticks * divisor)
                counter = TM_Reload(i)
            End While
            TM_Counter(i) = CUShort(counter + ticks)
        Next
    End Sub

    Private Sub TimerOverflow(i As Integer, atClock As Long)
        If (TM_Control(i) And &H40) <> 0 Then RequestInterrupt(1 << (3 + i), atClock)
        If i < 2 AndAlso APU IsNot Nothing Then
            If i = ((APU.SOUNDCNT_H >> 10) And 1) Then APU.TriggerFIFOA()
            If i = ((APU.SOUNDCNT_H >> 14) And 1) Then APU.TriggerFIFOB()
        End If
        If i < 3 AndAlso (TM_Control(i + 1) And &H84) = &H84 Then
            If TM_Counter(i + 1) = &HFFFFUS Then
                TM_Counter(i + 1) = TM_Reload(i + 1)
                TimerOverflow(i + 1, atClock)
            Else
                TM_Counter(i + 1) += 1US
            End If
        End If
    End Sub
End Class
