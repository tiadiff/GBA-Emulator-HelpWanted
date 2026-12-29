Imports System.IO

Partial Public Class GBACore
    ' Il comparatore confronta X=0..255, anche oltre i 240 dot visibili. Al
    ' compositing la selezione dei layer e il permesso SFX hanno fasi diverse.
    Private Const WindowLayerPhase As Integer = 46
    Private Const WindowFxPhase As Integer = 48
    Private winHFlags, winVFlags, winNextEdge, winNextLayer, winNextFx As Integer
    Private ReadOnly winLineBits(239) As Byte
    ' Per pixel: byte basso = senza copertura OBJ, alto = con copertura OBJ.
    ' L'OAM resta gestita dal renderer differito. Nessuna lista di eventi illimitata.
    Private ReadOnly winPairs(38399) As UShort

    Private Shared Function PastDots(clock As Integer, phase As Integer, limit As Integer) As Integer
        Return Math.Clamp((clock - phase + 3) >> 2, 0, limit)
    End Function

    Private Shared Sub CompareWindowEdge(ByRef flags As Integer, mask As Integer, coordinate As Integer, bounds As UShort)
        If coordinate = (bounds >> 8) Then flags = flags Or mask
        ' Entrambi uguali: lo stop prevale sullo start.
        If coordinate = (bounds And 255) Then flags = flags And Not mask
    End Sub

    Private Sub BeginWindowLine(y As Integer)
        winNextEdge = 0
        winNextLayer = 0
        winNextFx = 0
        CompareWindowEdge(winVFlags, 1, y, ReadIO16(&H44))
        CompareWindowEdge(winVFlags, 2, y, ReadIO16(&H46))
    End Sub

    Private Sub ResetWindowRaster()
        winHFlags = 0
        winVFlags = 0
        Array.Clear(winLineBits)
        Array.Fill(winPairs, &H3F3FUS)
        BeginWindowLine(InternalVCount)
    End Sub

    Private Shared Function NextEdge(x As Integer, edge As Integer, limit As Integer) As Integer
        Return If(edge > x AndAlso edge < limit, edge, limit)
    End Function

    Private Sub AdvanceWindowEdges(limit As Integer)
        If winNextEdge >= limit Then Return
        Dim h0 = ReadIO16(&H40), h1 = ReadIO16(&H42)
        Dim x = winNextEdge
        While x < limit
            CompareWindowEdge(winHFlags, 1, x, h0)
            CompareWindowEdge(winHFlags, 2, x, h1)
            Dim stopAt = NextEdge(x, h0 >> 8, limit)
            stopAt = NextEdge(x, h0 And 255, stopAt)
            stopAt = NextEdge(x, h1 >> 8, stopAt)
            stopAt = NextEdge(x, h1 And 255, stopAt)
            If InternalVCount < 160 AndAlso x < 240 Then
                Array.Fill(winLineBits, CByte(winHFlags And winVFlags), x, Math.Min(stopAt, 240) - x)
            End If
            x = stopAt
        End While
        winNextEdge = limit
    End Sub

    Private Structure WindowRules
        Public Outside, First, Second, Both As UShort
        Public Function Pair(bits As Byte) As UShort
            Select Case bits
                Case 1 : Return First
                Case 2 : Return Second
                Case 3 : Return Both
                Case Else : Return Outside
            End Select
        End Function
    End Structure

    Private Shared Function WindowControls(display As UShort, inside As UShort, outside As UShort) As WindowRules
        Dim w0 = (display And &H2000US) <> 0, w1 = (display And &H4000US) <> 0
        Dim obj = (display And &H9000US) = &H9000US
        Dim lo = CInt(outside And 63US)
        Dim fallback = If(w0 OrElse w1 OrElse obj,
                          CUShort(lo Or (If(obj, (outside >> 8) And 63, lo) << 8)), &H3F3FUS)
        Dim r As New WindowRules With {.Outside = fallback,
            .First = If(w0, CUShort((inside And 63US) * &H101UI), fallback),
            .Second = If(w1, CUShort(((inside >> 8) And 63US) * &H101UI), fallback)}
        r.Both = If(w0, r.First, r.Second)
        Return r
    End Function

    ' Sincronizzazione pigra prima di una scrittura e al termine della riga:
    ' nessun ciclo CPU viene aggiunto e i pixel già campionati non vengono rifatti.
    Private Sub SyncWindowRaster(clock As Integer)
        AdvanceWindowEdges(PastDots(clock, 0, 256))
        Dim y = InternalVCount
        If y >= 160 Then Return
        Dim layerEnd = PastDots(clock, WindowLayerPhase, 240)
        Dim fxEnd = PastDots(clock, WindowFxPhase, 240)
        If layerEnd = winNextLayer AndAlso fxEnd = winNextFx Then Return
        Dim display = ReadIO16(0)
        If (DISPCNT_Line(y) And &H1000US) = 0 Then display = display And Not &H1000US
        Dim rule = WindowControls(display, ReadIO16(&H48), ReadIO16(&H4A))
        Dim row = y * 240
        If winNextFx < winNextLayer AndAlso winNextFx < fxEnd Then
            ' Al massimo un dot ha già scelto i layer ma non ancora il bit effetti.
            Dim i = row + winNextFx
            winPairs(i) = (winPairs(i) And Not &H2020US) Or (rule.Pair(winLineBits(winNextFx)) And &H2020US)
        End If
        If layerEnd > winNextLayer Then
            If (display And &H6000US) = 0 OrElse winVFlags = 0 Then
                Array.Fill(winPairs, rule.Outside, row + winNextLayer, layerEnd - winNextLayer)
            Else
                For x = winNextLayer To layerEnd - 1
                    winPairs(row + x) = rule.Pair(winLineBits(x))
                Next
            End If
        End If
        winNextLayer = layerEnd
        winNextFx = fxEnd
    End Sub

    Private Sub BuildWindowMask()
        SyncWindowRaster(CycleCount)
        For i = 0 To winPairs.Length - 1
            Dim pair = winPairs(i)
            WinMaskCache(i) = CByte(If(ObjWinPixelsCache(i), pair >> 8, pair And 63US))
        Next
    End Sub

    Private Shared Function OldWindow(coordinate As Integer, limits As UShort) As Boolean
        Dim first As Integer = limits >> 8, last As Integer = limits And 255
        If first > last Then Return coordinate >= first OrElse coordinate < last
        Return coordinate >= first AndAlso coordinate < last
    End Function

    Private Sub RestoreOldWindowRaster()
        ' Uno slot v1/v2 conosce solo i registri campionati per riga. Ricostruire
        ' l'immagine con la sua regola originale; non inventare scritture passate.
        For y = 0 To 159
            Dim r = WindowControls(DISPCNT_Line(y), WININ_Line(y), WINOUT_Line(y))
            Dim v0 = OldWindow(y, WIN0V_Line(y)), v1 = OldWindow(y, WIN1V_Line(y))
            For x = 0 To 239
                Dim bits As Byte = 0
                If v0 AndAlso OldWindow(x, WIN0H_Line(y)) Then bits = bits Or 1
                If v1 AndAlso OldWindow(x, WIN1H_Line(y)) Then bits = bits Or 2
                winPairs(y * 240 + x) = r.Pair(bits)
            Next
        Next
        Dim visible = InternalVCount < 160
        Dim h0 = If(visible, WIN0H_Line(InternalVCount), ReadIO16(&H40))
        Dim h1 = If(visible, WIN1H_Line(InternalVCount), ReadIO16(&H42))
        Dim v0reg = If(visible, WIN0V_Line(InternalVCount), ReadIO16(&H44))
        Dim v1reg = If(visible, WIN1V_Line(InternalVCount), ReadIO16(&H46))
        winVFlags = If(OldWindow(InternalVCount, v0reg), 1, 0) Or If(OldWindow(InternalVCount, v1reg), 2, 0)
        winNextEdge = PastDots(CycleCount, 0, 256)
        winNextLayer = If(visible, PastDots(CycleCount, WindowLayerPhase, 240), 0)
        winNextFx = If(visible, PastDots(CycleCount, WindowFxPhase, 240), 0)
        Dim previous = (winNextEdge + 255) And 255
        winHFlags = If(OldWindow(previous, h0), 1, 0) Or If(OldWindow(previous, h1), 2, 0)
        Array.Clear(winLineBits)
        For x = 0 To Math.Min(240, winNextEdge) - 1
            winLineBits(x) = CByte(winVFlags And (If(OldWindow(x, h0), 1, 0) Or If(OldWindow(x, h1), 2, 0)))
        Next
    End Sub

    Private Sub TransferWindowRaster(state As StateStream)
        state.Tag(&H31524E57UI) ' WNR1
        If Not state.Reading Then SyncWindowRaster(CycleCount)
        state.Field(winHFlags)
        state.Field(winVFlags)
        state.Field(winNextEdge)
        state.Field(winNextLayer)
        state.Field(winNextFx)
        state.Block(winLineBits)
        state.Block(winPairs)
        If state.Reading AndAlso ((winHFlags And Not 3) <> 0 OrElse (winVFlags And Not 3) <> 0 OrElse
            winNextEdge <> PastDots(CycleCount, 0, 256) OrElse
            winNextLayer <> If(InternalVCount < 160, PastDots(CycleCount, WindowLayerPhase, 240), 0) OrElse
            winNextFx <> If(InternalVCount < 160, PastDots(CycleCount, WindowFxPhase, 240), 0) OrElse
            winLineBits.Any(Function(bits) bits > 3) OrElse winPairs.Any(Function(p) (p And &HC0C0US) <> 0)) Then
            Throw New InvalidDataException("Stato raster delle finestre non valido.")
        End If
    End Sub
End Class
