Imports System.Collections.Generic
Imports NAudio.Wave

Partial Public Class GBACore
    Partial Public Class GBA_APU
        Private Core As GBACore

        ' NAudio Components
        Public WaveOut As WaveOutEvent
        Public WaveProvider As BufferedWaveProvider

        ' Osservatore host opzionale; non viene serializzato e non svuota la coda del core.
        Friend PcmObserver As Action(Of Long, Integer, Short, Short)
        Friend Const SAMPLE_RATE As Integer = 44100
        Private Const CpuRate As Integer = 16777216
        Private fsCycleAccumulator As Integer
        Private fsStep As Integer
        Private heldLeft As Single
        Private heldRight As Single
        Private pwmElapsed As Integer
        Private outputPhase As Integer
        Private leftAccum As Double
        Private rightAccum As Double

        ' Filtro Passa-Alto (DC Blocker)
        Private dcLeftIn As Single = 0, dcLeftOut As Single = 0
        Private dcRightIn As Single = 0, dcRightOut As Single = 0
        Private Const HPF_ALPHA As Single = 0.998F

        ' Registri globali
        Public SOUNDCNT_L As UShort
        Public SOUNDCNT_H As UShort
        Public SOUNDCNT_X As UShort
        Public SOUNDBIAS As UShort

        ' FIFO
        Public FIFOA As New Queue(Of SByte)(32)
        Public FIFOB As New Queue(Of SByte)(32)
        Private FIFOA_Val As SByte = 0
        Private FIFOB_Val As SByte = 0

        Private SampleBuffer As New List(Of Byte)(4096)

        ' Canali PSG
        Public Pulse1 As New PulseChannel(True)
        Public Pulse2 As New PulseChannel(False)
        Public Wave As New WaveChannel()
        Public Noise As New NoiseChannel()

        ' Buffer per Oscilloscopio
        Public Pulse1Buffer As New RingBuffer(512)
        Public Pulse2Buffer As New RingBuffer(512)
        Public WaveBuffer As New RingBuffer(512)
        Public NoiseBuffer As New RingBuffer(512)
        Public FifoABuffer As New RingBuffer(512)
        Public FifoBBuffer As New RingBuffer(512)
        Public MasterLBuffer As New RingBuffer(512)
        Public MasterRBuffer As New RingBuffer(512)
        Private oscDecimationCounter As Integer = 0

        Public Sub New(core As GBACore, Optional playAudio As Boolean = True)
            Me.Core = core
            WaveProvider = New BufferedWaveProvider(New WaveFormat(SAMPLE_RATE, 16, 2))
            WaveProvider.BufferLength = SAMPLE_RATE * 2 * 2 ' 1 sec buffer
            WaveProvider.DiscardOnBufferOverflow = True
            If Not playAudio Then Return

            WaveOut = New WaveOutEvent()
            WaveOut.Init(WaveProvider)
            WaveOut.Play()
        End Sub

        Private _masterVolume As Single = 1.0F
        Public Property MasterVolume As Single
            Get
                Return _masterVolume
            End Get
            Set(value As Single)
                _masterVolume = value
                If WaveOut IsNot Nothing Then
                    Try
                        WaveOut.Volume = _masterVolume
                    Catch
                    End Try
                End If
            End Set
        End Property

        Public Sub StopAudio()
            If WaveOut IsNot Nothing Then
                WaveOut.Stop()
                WaveOut.Dispose()
                WaveOut = Nothing
            End If
        End Sub

        Public Sub PauseAudio()
            If WaveOut IsNot Nothing AndAlso WaveOut.PlaybackState = PlaybackState.Playing Then
                WaveOut.Pause()
            End If
        End Sub

        Public Sub ResumeAudio()
            If WaveOut IsNot Nothing AndAlso WaveOut.PlaybackState = PlaybackState.Paused Then
                WaveOut.Play()
            ElseIf WaveOut Is Nothing Then
                WaveOut = New WaveOutEvent()
                WaveOut.Init(WaveProvider)
                WaveOut.Play()
            End If
        End Sub

        Public Sub Reset()
            FIFOA.Clear()
            FIFOB.Clear()
            FIFOA_Val = 0
            FIFOB_Val = 0
            SOUNDCNT_L = 0
            SOUNDCNT_H = 0
            SOUNDCNT_X = 0
            SOUNDBIAS = &H200
            If WaveProvider IsNot Nothing Then WaveProvider.ClearBuffer()

            SampleBuffer.Clear()
            outputPhase = 0
            leftAccum = 0
            rightAccum = 0
            dcLeftIn = 0 : dcLeftOut = 0
            dcRightIn = 0 : dcRightOut = 0
            lpLeftOut = 0 : lpRightOut = 0
            oscDecimationCounter = 0
            ResetPSGRegisters()
            Array.Clear(Wave.WaveRAM(0))
            Array.Clear(Wave.WaveRAM(1))
        End Sub

        Friend Sub PushFIFO(second As Boolean, value As UInteger, count As Integer)
            Dim target = If(second, FIFOB, FIFOA)
            For i = 0 To count - 1
                If target.Count = 32 Then Exit For
                target.Enqueue(CSByte(value And &HFFUI))
                value >>= 8
            Next
        End Sub

        Public Sub PushFIFOA(val32 As UInteger)
            PushFIFO(False, val32, 4)
        End Sub

        Public Sub PushFIFOB(val32 As UInteger)
            PushFIFO(True, val32, 4)
        End Sub

        Public Sub ResetFIFOA()
            FIFOA.Clear()
            FIFOA_Val = 0
        End Sub

        Public Sub ResetFIFOB()
            FIFOB.Clear()
            FIFOB_Val = 0
        End Sub

        Public Sub TriggerFIFOA()
            If FIFOA.Count > 0 Then
                FIFOA_Val = FIFOA.Dequeue()
            End If
            If FIFOA.Count <= 16 Then
                Core.TriggerSoundDMA(&H40000A0UI)
            End If
        End Sub

        Public Sub TriggerFIFOB()
            If FIFOB.Count > 0 Then
                FIFOB_Val = FIFOB.Dequeue()
            End If
            If FIFOB.Count <= 16 Then
                Core.TriggerSoundDMA(&H40000A4UI)
            End If
        End Sub

        Private Sub ClockSequencer()
            If (fsStep And 1) = 0 Then
                Pulse1.ClockLength()
                Pulse2.ClockLength()
                Wave.ClockLength()
                Noise.ClockLength()
            End If
            If fsStep = 2 OrElse fsStep = 6 Then Pulse1.ClockSweep()
            If fsStep = 7 Then
                Pulse1.ClockEnvelope()
                Pulse2.ClockEnvelope()
                Noise.ClockEnvelope()
            End If
            fsStep = (fsStep + 1) And 7
        End Sub

        Public Sub StepAPU(cycles As Integer)
            If (SOUNDCNT_X And &H80) = 0 Then Return
            ' Un passo della CPU non equivale a un campione. SOUNDBIAS sceglie
            ' un clock PWM da 32 a 256 KiHz e da 9 a 6 bit di risoluzione.
            Dim mode As Integer = SOUNDBIAS >> 14
            Dim period = 512 >> mode
            While cycles > 0
                Dim span = Math.Min(cycles, period - (fsCycleAccumulator And (period - 1)))
                Pulse1.StepChannel(span)
                Pulse2.StepChannel(span)
                Wave.StepChannel(span)
                Noise.StepChannel(span)
                pwmElapsed += span
                fsCycleAccumulator += span
                cycles -= span
                If fsCycleAccumulator = 32768 Then
                    fsCycleAccumulator = 0
                    ClockSequencer()
                End If
                If (fsCycleAccumulator And (period - 1)) = 0 Then
                    OutputHeldSample(pwmElapsed, cycles)
                    pwmElapsed = 0
                    Dim l As Single = 0
                    Dim r As Single = 0
                    If Not Core.FastForwarding Then MixAudio(l, r)
                    heldLeft = Quantize(l, mode)
                    heldRight = Quantize(r, mode)
                End If
            End While
        End Sub

        Private Function Quantize(level As Single, mode As Integer) As Single
            Dim bias As Integer = SOUNDBIAS And &H3FEUS
            Dim dac = Math.Clamp(bias + CInt(Math.Floor(level * 0.5F)), 0, 1023)
            Dim mask = -2 << mode
            Return 2.0F * ((dac And mask) - (bias And mask))
        End Function

        ' Ricampionamento con accumulatore intero: integra il segnale tenuto
        ' tra due fronti PWM, dividendo un intervallo se attraversa il confine PCM.
        Private Sub OutputHeldSample(clocks As Integer, clocksAfter As Integer)
            Dim ticks = clocks * SAMPLE_RATE
            While ticks > 0
                Dim portion = Math.Min(ticks, CpuRate - outputPhase)
                leftAccum += CDbl(heldLeft) * portion
                rightAccum += CDbl(heldRight) * portion
                outputPhase += portion
                ticks -= portion
                If outputPhase = CpuRate Then
                    OutputSampleToNAudio(CSng(leftAccum / CpuRate), CSng(rightAccum / CpuRate), clocksAfter, ticks)
                    UpdateOscilloscope()
                    outputPhase = 0
                    leftAccum = 0
                    rightAccum = 0
                End If
            End While
        End Sub

        Private Sub MixAudio(ByRef left As Single, ByRef right As Single)
            ' Costruisci i volumi dei canali FIFO
            Dim dsVolA = If((SOUNDCNT_H And 4) <> 0, 1.0F, 0.5F)
            Dim dsVolB = If((SOUNDCNT_H And 8) <> 0, 1.0F, 0.5F)

            Dim mask = ConfigManager.CurrentConfig.AudioChannelMask
            Dim outA = If((mask And 16) <> 0, FIFOA_Val * dsVolA * 4.0F, 0.0F)
            Dim outB = If((mask And 32) <> 0, FIFOB_Val * dsVolB * 4.0F, 0.0F)

            ' Routing FIFO
            If (SOUNDCNT_H And &H100) <> 0 Then right += outA
            If (SOUNDCNT_H And &H200) <> 0 Then left += outA
            If (SOUNDCNT_H And &H1000) <> 0 Then right += outB
            If (SOUNDCNT_H And &H2000) <> 0 Then left += outB

            ' Volume PSG Ratio
            Dim psgVolRatio As Single = 0.25F
            Select Case SOUNDCNT_H And 3
                Case 0 : psgVolRatio = 0.25F
                Case 1 : psgVolRatio = 0.5F
                Case 2 : psgVolRatio = 1.0F
                Case 3 : psgVolRatio = 0.25F
            End Select

            Dim leftMasterVol = (SOUNDCNT_L >> 4) And 7
            Dim rightMasterVol = SOUNDCNT_L And 7

            Dim psgL As Single = 0
            Dim psgR As Single = 0

            Dim outP1 = If((mask And 1) <> 0, Pulse1.GetSample() * 8.0F, 0.0F)
            Dim outP2 = If((mask And 2) <> 0, Pulse2.GetSample() * 8.0F, 0.0F)
            Dim outWv = If((mask And 4) <> 0, Wave.GetSample() * 16.0F, 0.0F)
            Dim outNs = If((mask And 8) <> 0, Noise.GetSample() * 8.0F, 0.0F)

            ' Routing PSG
            If (SOUNDCNT_L And &H100) <> 0 Then psgR += outP1
            If (SOUNDCNT_L And &H200) <> 0 Then psgR += outP2
            If (SOUNDCNT_L And &H400) <> 0 Then psgR += outWv
            If (SOUNDCNT_L And &H800) <> 0 Then psgR += outNs

            If (SOUNDCNT_L And &H1000) <> 0 Then psgL += outP1
            If (SOUNDCNT_L And &H2000) <> 0 Then psgL += outP2
            If (SOUNDCNT_L And &H4000) <> 0 Then psgL += outWv
            If (SOUNDCNT_L And &H8000) <> 0 Then psgL += outNs

            left += (psgL * psgVolRatio * ((leftMasterVol + 1) / 8.0F))
            right += (psgR * psgVolRatio * ((rightMasterVol + 1) / 8.0F))
        End Sub

        ' Variabili per il Filtro Passa-Basso (Simula il filtro analogico del GBA a ~4kHz)
        Private lpLeftOut As Single = 0
        Private lpRightOut As Single = 0
        Private Const LPF_ALPHA As Single = 0.45F ' Approssimazione per fc=4kHz a 44100Hz

        Private Sub OutputSampleToNAudio(left As Single, right As Single, clocksAfter As Integer, tailTicks As Integer)
            ' Filtro Passa-Alto (Rimuove il Bias DC per evitare clipping catastrofici)
            dcLeftOut = left - dcLeftIn + HPF_ALPHA * dcLeftOut
            dcLeftIn = left

            dcRightOut = right - dcRightIn + HPF_ALPHA * dcRightOut
            dcRightIn = right

            ' Filtro Passa-Basso (Rimuove il fischio e aliasing ad alta frequenza del PWM e sample rate bassi)
            lpLeftOut = lpLeftOut + LPF_ALPHA * (dcLeftOut - lpLeftOut)
            lpRightOut = lpRightOut + LPF_ALPHA * (dcRightOut - lpRightOut)

            ' Scalatura in 16-bit PCM (+/- 32767)
            Dim l_sample = CInt(lpLeftOut * 21.0F)
            Dim r_sample = CInt(lpRightOut * 21.0F)

            If l_sample < -32768 Then l_sample = -32768
            If l_sample > 32767 Then l_sample = 32767
            If r_sample < -32768 Then r_sample = -32768
            If r_sample > 32767 Then r_sample = 32767

            If PcmObserver IsNot Nothing Then
                ' L'evento cade tailTicks prima del fronte PWM, in unità di 1/SAMPLE_RATE di clock ARM.
                PcmObserver(Core.TotalCycles - clocksAfter, tailTicks, CShort(l_sample), CShort(r_sample))
            End If
            SampleBuffer.Add(CByte(l_sample And &HFF))
            SampleBuffer.Add(CByte((l_sample >> 8) And &HFF))
            SampleBuffer.Add(CByte(r_sample And &HFF))
            SampleBuffer.Add(CByte((r_sample >> 8) And &HFF))

            If SampleBuffer.Count >= 2048 Then
                If WaveProvider.BufferedBytes < WaveProvider.BufferLength - SampleBuffer.Count Then
                    WaveProvider.AddSamples(SampleBuffer.ToArray(), 0, SampleBuffer.Count)
                End If
                SampleBuffer.Clear()
            End If
        End Sub

        Private Sub UpdateOscilloscope()
            oscDecimationCounter += 1
            If oscDecimationCounter >= 4 Then
                oscDecimationCounter = 0
                Pulse1Buffer.Push(Pulse1.GetSample())
                Pulse2Buffer.Push(Pulse2.GetSample())
                WaveBuffer.Push(Wave.GetSample())
                NoiseBuffer.Push(Noise.GetSample())
                FifoABuffer.Push(CSng(FIFOA_Val))
                FifoBBuffer.Push(CSng(FIFOB_Val))
                MasterLBuffer.Push(lpLeftOut)
                MasterRBuffer.Push(lpRightOut)
            End If
        End Sub



        Public Sub ResetPSGRegisters()
            SOUNDCNT_L = 0
            fsCycleAccumulator = 0
            fsStep = 0
            heldLeft = 0
            heldRight = 0
            pwmElapsed = 0
            Pulse1.NR10 = 0
            Pulse1.NR11 = 0 : Pulse1.NR12 = 0 : Pulse1.NR13 = 0 : Pulse1.NR14 = 0
            Pulse2.NR11 = 0 : Pulse2.NR12 = 0 : Pulse2.NR13 = 0 : Pulse2.NR14 = 0
            Wave.NR30 = 0 : Wave.NR31 = 0 : Wave.NR32 = 0 : Wave.NR33 = 0 : Wave.NR34 = 0
            Noise.NR41 = 0 : Noise.NR42 = 0 : Noise.NR43 = 0 : Noise.NR44 = 0
            Pulse1.Reset()
            Pulse2.Reset()
            Wave.Reset()
            Noise.Reset()
        End Sub

    End Class
End Class
