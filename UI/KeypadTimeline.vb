' Handoff tra i produttori host e l'unico thread che può toccare il core.
' I timestamp dell'intervallo host appena trascorso sono riprodotti, in ordine,
' nel prossimo frame GBA. Non si modifica VCOUNT e non si aggiunge jitter.
Public NotInheritable Class KeypadTimeline
    Private Const Released As UShort = &H3FFUS
    Private Const Capacity As Integer = 512
    Private Structure Sample
        Public Time As Long
        Public Pins As UShort
    End Structure

    Private ReadOnly clock As TimeProvider
    Private ReadOnly gate As New Object()
    Private ReadOnly incoming As New Collections.Generic.Queue(Of Sample)()
    Private keyboard As UShort = Released, pad As UShort = Released
    Private live As Boolean
    Private origin As Long
    Private initial As UShort
    Private newRun As Boolean
    ' Al massimo 512 transizioni più lo stato iniziale. Solo il consumatore usa questa lista.
    Private ReadOnly ready(Capacity) As Sample
    Private count, cursor As Integer

    Public Sub New(Optional provider As TimeProvider = Nothing)
        clock = If(provider, TimeProvider.System)
    End Sub

    Public Sub SetKeyboard(pins As UShort)
        Publish(pins, True)
    End Sub

    Public Sub SetGamepad(pins As UShort)
        Publish(pins, False)
    End Sub

    Private Sub Publish(pins As UShort, fromKeyboard As Boolean)
        SyncLock gate
            Dim old = CUShort(keyboard And pad)
            pins = pins And Released
            If fromKeyboard Then keyboard = pins Else pad = pins
            Dim combined = CUShort(keyboard And pad)
            If Not live OrElse old = combined Then Return
            ' Sono snapshot completi: anche dopo un sovraccarico lo stato finale
            ' non può lasciare un tasto bloccato. Il caso normale non perde eventi.
            If incoming.Count = Capacity Then incoming.Dequeue()
            incoming.Enqueue(New Sample With {.Time = clock.GetTimestamp(), .Pins = combined})
        End SyncLock
    End Sub

    Public Sub BeginRun()
        SyncLock gate
            incoming.Clear()
            origin = clock.GetTimestamp()
            initial = CUShort(keyboard And pad)
            live = True
            newRun = True
        End SyncLock
        cursor = 0
        count = 0
    End Sub

    Public Sub EndRun()
        SyncLock gate
            live = False
            incoming.Clear()
        End SyncLock
        cursor = 0
        count = 0
    End Sub

    Public Function BeginFrame(core As GBACore) As Long
        Dim pending = ApplyDue(core)
        If pending <> Long.MaxValue Then Return pending
        CollectFrame(core)
        Return ApplyDue(core)
    End Function

    Private Sub CollectFrame(core As GBACore)
        Dim start = core.TotalCycles, span = core.CyclesUntilFrame
        SyncLock gate
            Dim now = clock.GetTimestamp()
            Dim duration = Math.Max(1L, now - origin)
            count = 0
            cursor = 0
            If newRun Then
                ready(0) = New Sample With {.Time = start, .Pins = initial}
                count = 1
                newRun = False
            End If
            While incoming.Count <> 0
                Dim e = incoming.Dequeue()
                Dim delta = Math.Clamp(e.Time - origin, 0L, duration)
                Dim offset = Math.Min(span - 1, CInt(Math.Floor(CDbl(delta) * span / duration)))
                ready(count) = New Sample With {.Time = start + offset, .Pins = e.Pins}
                count += 1
            End While
            origin = now
        End SyncLock
    End Sub

    ' Nessun prossimo VBlank in STOP. I timestamp già raccolti sono reali:
    ' consegna le transizioni in ordine e fermati alla prima che può svegliare
    ' il guest, mantenendo le distanze fra gli eventi rimasti in coda.
    Public Function PumpStopped(core As GBACore) As Boolean
        If Not core.IsStopped Then Return False
        If core.StopWakePending OrElse ConsumeUntilWake(core) Then Return True
        CollectFrame(core)
        Return ConsumeUntilWake(core)
    End Function

    Private Function ConsumeUntilWake(core As GBACore) As Boolean
        While cursor < count
            Dim eventClock = ready(cursor).Time
            core.KeyState = ready(cursor).Pins
            cursor += 1
            If core.StopWakePending Then
                For i = cursor To count - 1
                    ready(i).Time = core.TotalCycles + Math.Max(0L, ready(i).Time - eventClock)
                Next
                Return True
            End If
        End While
        Return False
    End Function

    Public Function ApplyDue(core As GBACore) As Long
        While cursor < count AndAlso ready(cursor).Time <= core.TotalCycles
            core.KeyState = ready(cursor).Pins
            cursor += 1
        End While
        Return If(cursor < count, ready(cursor).Time, Long.MaxValue)
    End Function
End Class
