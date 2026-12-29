Imports System.IO

Partial Public Class GBACore
    Partial Public Class GBA_APU
        ' Solo stato emulato. Il dispositivo, il volume dell'utente e la coda
        ' di audio già consegnata a NAudio non fanno parte della cartuccia.
        Friend Sub TransferState(state As StateStream)
            state.Field(SOUNDCNT_L)
            state.Field(SOUNDCNT_H)
            state.Field(SOUNDCNT_X)
            state.Field(SOUNDBIAS)
            state.Field(fsCycleAccumulator)
            state.Field(fsStep)
            state.Field(heldLeft)
            state.Field(heldRight)
            state.Field(pwmElapsed)
            state.Field(outputPhase)
            state.Field(leftAccum)
            state.Field(rightAccum)
            state.Field(dcLeftIn)
            state.Field(dcLeftOut)
            state.Field(dcRightIn)
            state.Field(dcRightOut)
            state.Field(lpLeftOut)
            state.Field(lpRightOut)
            state.Field(FIFOA_Val)
            state.Field(FIFOB_Val)
            If fsCycleAccumulator < 0 OrElse fsCycleAccumulator >= 32768 OrElse fsStep < 0 OrElse fsStep > 7 OrElse
                outputPhase < 0 OrElse outputPhase >= CpuRate OrElse pwmElapsed < 0 OrElse pwmElapsed >= 512 Then
                Throw New InvalidDataException("Fase del mixer non valida.")
            End If
            TransferFifo(state, FIFOA)
            TransferFifo(state, FIFOB)
            Pulse1.TransferState(state)
            Pulse2.TransferState(state)
            Wave.TransferState(state)
            Noise.TransferState(state)

            ' Blocco PCM in preparazione, non ancora inviato al dispositivo.
            Dim count = SampleBuffer.Count
            state.Field(count)
            If count < 0 OrElse count >= 2048 OrElse (count And 3) <> 0 Then
                Throw New InvalidDataException("Blocco PCM non valido.")
            End If
            Dim pending = If(state.Reading, New Byte(count - 1) {}, SampleBuffer.ToArray())
            state.Block(pending)
            If state.Reading Then
                SampleBuffer.Clear()
                SampleBuffer.AddRange(pending)
                oscDecimationCounter = 0
            End If
        End Sub

        Private Shared Sub TransferFifo(state As StateStream, fifo As Queue(Of SByte))
            Dim count = fifo.Count
            state.Field(count)
            If count < 0 OrElse count > 32 Then Throw New InvalidDataException("Coda audio non valida.")
            Dim data = If(state.Reading, New SByte(count - 1) {}, fifo.ToArray())
            state.Block(data)
            If state.Reading Then
                fifo.Clear()
                For Each sample In data
                    fifo.Enqueue(sample)
                Next
            End If
        End Sub

        Partial Public Class PulseChannel
            Friend Sub TransferState(state As StateStream)
                state.Field(NR10)
                state.Field(NR11)
                state.Field(NR12)
                state.Field(NR13)
                state.Field(NR14)
                state.Field(Enable)
                state.Field(FreqReg)
                state.Field(FreqTimer)
                state.Field(DutyPos)
                state.Field(EnvVol)
                state.Field(EnvTimer)
                state.Field(SweepTimer)
                state.Field(SweepShadowFreq)
                state.Field(SweepEnable)
                state.Field(LengthCounter)
                If FreqReg < 0 OrElse FreqReg >= 2048 OrElse FreqTimer < 0 OrElse DutyPos < 0 OrElse DutyPos > 7 Then
                    Throw New InvalidDataException("Stato del canale a impulsi non valido.")
                End If
            End Sub
        End Class

        Partial Public Class WaveChannel
            Friend Sub TransferState(state As StateStream)
                state.Field(NR30)
                state.Field(NR31)
                state.Field(NR32)
                state.Field(NR33)
                state.Field(NR34)
                state.Field(Enable)
                state.Field(FreqReg)
                state.Field(FreqTimer)
                state.Field(WavePos)
                state.Field(LengthCounter)
                state.Block(WaveRAM(0))
                state.Block(WaveRAM(1))
                If FreqReg < 0 OrElse FreqReg >= 2048 OrElse FreqTimer < 0 OrElse WavePos < 0 OrElse WavePos > 63 Then
                    Throw New InvalidDataException("Stato della wavetable non valido.")
                End If
            End Sub
        End Class

        Partial Public Class NoiseChannel
            Friend Sub TransferState(state As StateStream)
                state.Field(NR41)
                state.Field(NR42)
                state.Field(NR43)
                state.Field(NR44)
                state.Field(Enable)
                state.Field(LFSR)
                state.Field(FreqTimer)
                state.Field(EnvVol)
                state.Field(EnvTimer)
                state.Field(LengthCounter)
                If LFSR < 0 OrElse LFSR > &H7FFF OrElse FreqTimer < 0 Then
                    Throw New InvalidDataException("Stato del canale rumore non valido.")
                End If
            End Sub
        End Class
    End Class
End Class
