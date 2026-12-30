Imports NAudio.Wave

Partial Public Class GBACore
    Partial Public NotInheritable Class MultiplayerCable
        ' Il monitor è opzionale; i core e lo scheduler non dipendono dal dispositivo Windows.
        Public Function OpenAudioMonitor() As LocalLinkAudio
            CheckBoundary()
            If monitor IsNot Nothing Then Throw New InvalidOperationException("Monitor audio già collegato.")
            If members.Any(Function(c) c.APU Is Nothing) Then Throw New InvalidOperationException("Serve un'APU per ogni GBA.")
            monitor = New LocalLinkAudio(Me, members.Select(Function(c) c.APU).ToArray())
            Return monitor
        End Function

        Friend Function CommonClock(parent As Boolean, localClock As Long) As Long
            Return localClock + offsets(If(parent, 0, 1))
        End Function

        Friend Function SeatClock(seat As Integer, localClock As Long) As Long
            Return localClock + offsets(seat)
        End Function

        Friend ReadOnly Property AudioBoundary As Long
            Get
                CheckBoundary()
                Return target
            End Get
        End Property

        Friend Sub CloseAudioMonitor(value As LocalLinkAudio)
            If monitor Is value Then monitor = Nothing
        End Sub
    End Class
End Class

' Solo il thread emulatore produce PCM. Il lettore NAudio legge unicamente la FIFO
' di presentazione sotto lock: non accede ai core, al cavo o ai file di salvataggio.
Public NotInheritable Class LocalLinkAudio
    Implements IDisposable

    Public Enum Source
        Both
        Parent
        Child
        Muted
        Third
        Fourth
    End Enum

    Public Const SampleRate As Integer = GBACore.GBA_APU.SAMPLE_RATE
    Private Const ClockRate As Long = 16777216
    Private Const PwmLag As Long = 512 ' Il convertitore emette solo al successivo fronte PWM.
    Private Const Horizon As Integer = 8192 ' Include il possibile anticipo di istruzioni/DMA.
    Public Const BufferFrames As Integer = 8192 ' Meno di 190 ms; scartare i campioni più vecchi, non aggiungere latenza.
    Private Shared ReadOnly Format As New WaveFormat(SampleRate, 16, 2)
    Private ReadOnly wire As GBACore.MultiplayerCable
    Private ReadOnly sources As GBACore.GBA_APU()
    Private ReadOnly leftSamples, rightSamples As Short(,)
    Private soloSeat As Integer = -1
    Private ReadOnly fifo(BufferFrames * 4 - 1) As Byte
    Private ReadOnly gate As New Object()
    Private mode As Source = Source.Muted
    Private gain As Single
    Private epoch, origin, nextFrame As Long
    Private head, queued, silenceBytes As Integer ' Byte, non frame: IWaveProvider.Read accetta conteggi arbitrari.
    Private discarded As Long
    Private closed As Boolean

    Friend Sub New(cable As GBACore.MultiplayerCable, channels As GBACore.GBA_APU())
        wire = cable
        sources = channels
        leftSamples = New Short(channels.Length - 1, Horizon - 1) {}
        rightSamples = New Short(channels.Length - 1, Horizon - 1) {}
        For i = 0 To channels.Length - 1
            Dim seat = i
            sources(i).PcmObserver = Sub(edge, tail, l, r) Capture(seat, edge, tail, l, r)
        Next
    End Sub

    Private Shared Function SoloIndex(selection As Source) As Integer
        Select Case selection
            Case Source.Parent : Return 0
            Case Source.Child : Return 1
            Case Source.Third : Return 2
            Case Source.Fourth : Return 3
            Case Else : Return -1
        End Select
    End Function

    Public ReadOnly Property QueuedBytes As Integer
        Get
            SyncLock gate
                Return queued
            End SyncLock
        End Get
    End Property

    Public ReadOnly Property DroppedFrames As Long
        Get
            SyncLock gate
                Return discarded
            End SyncLock
        End Get
    End Property

    ' Solo sul thread proprietario, tra due Advance. Ogni nuovo lettore invalida
    ' i precedenti: un callback tardivo ottiene zeri senza consumare il nuovo audio.
    Public Function BeginOutput(selection As Source, Optional volume As Single = 1.0F) As IWaveProvider
        If closed Then Throw New ObjectDisposedException(NameOf(LocalLinkAudio))
        Dim solo = SoloIndex(selection)
        If Not [Enum].IsDefined(selection) OrElse solo >= sources.Length Then Throw New ArgumentOutOfRangeException(NameOf(selection))
        If Not Single.IsFinite(volume) OrElse volume < 0 OrElse volume > 1 Then Throw New ArgumentOutOfRangeException(NameOf(volume))
        StopOutput()
        mode = selection
        soloSeat = solo
        gain = volume
        Return New Reader(Me, epoch)
    End Function

    Public Sub StopOutput()
        If closed Then Return
        origin = wire.AudioBoundary
        mode = Source.Muted
        nextFrame = 0
        Array.Clear(leftSamples)
        Array.Clear(rightSamples)
        SyncLock gate
            epoch += 1
            head = 0
            queued = 0
            silenceBytes = 0
            discarded = 0
        End SyncLock
    End Sub

    ' Calcolo razionale senza moltiplicare l'intero clock assoluto per 44100.
    Private Shared Function FramesAt(clocks As Long, correction As Long) As Long
        Return (clocks >> 24) * SampleRate + ((((clocks And (ClockRate - 1)) * SampleRate) + correction) >> 24)
    End Function

    Private Sub Capture(seat As Integer, edge As Long, tail As Integer, l As Short, r As Short)
        If mode = Source.Muted Then Return
        Dim delta = wire.SeatClock(seat, edge) - origin
        ' Il campione al bordo esatto chiude il frame precedente.
        Dim frame = FramesAt(delta, -CLng(tail) - 1)
        If frame < nextFrame OrElse frame - nextFrame >= Horizon Then Return
        Dim i = CInt(frame And (Horizon - 1))
        leftSamples(seat, i) = l
        rightSamples(seat, i) = r
    End Sub

    Private Sub Encode(value As Integer, at As Integer)
        Dim scaled = CInt(value * gain)
        fifo(at) = CByte(scaled And &HFF)
        fifo(at + 1) = CByte((scaled >> 8) And &HFF)
    End Sub

    Friend Sub Commit(target As Long)
        If mode = Source.Muted Then Return
        Dim limit = FramesAt(Math.Max(0L, target - origin - PwmLag), 0)
        SyncLock gate
            Dim tail = (head + queued) Mod fifo.Length
            While nextFrame < limit
                Dim i = CInt(nextFrame And (Horizon - 1))
                Dim l As Integer = 0, r As Integer = 0
                For seat = 0 To sources.Length - 1
                    If soloSeat < 0 OrElse soloSeat = seat Then
                        l += leftSamples(seat, i)
                        r += rightSamples(seat, i)
                    End If
                    leftSamples(seat, i) = 0
                    rightSamples(seat, i) = 0
                Next
                If soloSeat < 0 Then
                    l = l \ sources.Length
                    r = r \ sources.Length
                End If
                If queued > fifo.Length - 4 Then
                    ' I lettori normali sono allineati al frame; conservare anche
                    ' la fase di un lettore che ha richiesto un numero dispari di byte.
                    head = (head + 4) Mod fifo.Length
                    queued -= 4
                    discarded += 1
                End If
                Encode(l, tail)
                Encode(r, tail + 2)
                tail = (tail + 4) Mod fifo.Length
                queued += 4
                nextFrame += 1
            End While
        End SyncLock
    End Sub

    Private Function Read(id As Long, buffer As Byte(), offset As Integer, count As Integer) As Integer
        ArgumentNullException.ThrowIfNull(buffer)
        If offset < 0 OrElse count < 0 OrElse offset > buffer.Length - count Then Throw New ArgumentOutOfRangeException()
        SyncLock gate
            If id <> epoch Then
                Array.Clear(buffer, offset, count)
                Return count
            End If
            Dim prefix = Math.Min(silenceBytes, count)
            Array.Clear(buffer, offset, prefix)
            silenceBytes -= prefix
            Dim take = Math.Min(queued, count - prefix)
            Dim first = Math.Min(take, fifo.Length - head)
            System.Buffer.BlockCopy(fifo, head, buffer, offset + prefix, first)
            If take > first Then System.Buffer.BlockCopy(fifo, 0, buffer, offset + prefix + first, take - first)
            head = (head + take) Mod fifo.Length
            queued -= take
            Dim missing = count - prefix - take
            If missing > 0 Then
                Array.Clear(buffer, offset + prefix + take, missing)
                ' Un callback non allineato può consumare parte di un frame di silenzio.
                ' Completarlo prima di emettere il prossimo campione sinistro.
                silenceBytes = (-missing) And 3
            End If
        End SyncLock
        Return count
    End Function

    Private NotInheritable Class Reader
        Implements IWaveProvider
        Private ReadOnly owner As LocalLinkAudio
        Private ReadOnly id As Long
        Public Sub New(output As LocalLinkAudio, generation As Long)
            owner = output
            id = generation
        End Sub
        Public ReadOnly Property WaveFormat As WaveFormat Implements IWaveProvider.WaveFormat
            Get
                Return Format
            End Get
        End Property
        Public Function Read(buffer As Byte(), offset As Integer, count As Integer) As Integer Implements IWaveProvider.Read
            Return owner.Read(id, buffer, offset, count)
        End Function
    End Class

    Public Sub Dispose() Implements IDisposable.Dispose
        If closed Then Return
        StopOutput()
        For Each apu In sources
            apu.PcmObserver = Nothing
        Next
        wire.CloseAudioMonitor(Me)
        closed = True
    End Sub
End Class
