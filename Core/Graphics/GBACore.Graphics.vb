Imports System.Drawing
Imports System.Runtime.InteropServices

Partial Public Class GBACore
    Public FramePixels(38399) As Integer
    Private WinMaskCache(38399) As Byte
    Private ObjWinPixelsCache(38399) As Boolean
    Private ReadOnly objFetch(159) As ObjFetchLine
    Private ReadOnly objPaletteOffset(38399) As UShort
    Private ReadOnly objAttributes(38399) As Byte

    ' BGR555 oppure indice palette con bit 15 alto; i bit superiori identificano il layer.
    ' Solo il secondo pixel visibile può contribuire alla trasparenza.
    Private ReadOnly frontPixels(38399) As Integer
    Private ReadOnly behindPixels(38399) As Integer
    Private Const LayerObj As Integer = 16
    Private Const LayerBackdrop As Integer = 32
    Private Const SemiTransparent As Integer = 64

    Private Function ReadIO16(offset As UInteger) As UShort
        Dim addr = CInt(offset And &H3FF)
        Return CUShort(IO(addr) Or (CUShort(IO(addr + 1)) << 8))
    End Function

    Private Function ReadIO32(offset As UInteger) As UInteger
        Dim addr = CInt(offset And &H3FF)
        Return CUInt(IO(addr)) Or (CUInt(IO(addr + 1)) << 8) Or (CUInt(IO(addr + 2)) << 16) Or (CUInt(IO(addr + 3)) << 24)
    End Function

    Public Sub RenderFrame()
        If clockStopped Then Return ' Lo schermo host mantiene l'ultimo frame già presentato.
        Array.Clear(objPaletteOffset)
        Array.Clear(objAttributes)
        Array.Clear(ObjWinPixelsCache)
        Array.Clear(behindPixels)

        ' Disegna il colore di sfondo (Backdrop) - Colore 0 della Palette
        For y As Integer = 0 To 159
            Dim backdrop = (LayerBackdrop << 16) Or CInt(LineColor(y, 0))
            Array.Fill(frontPixels, backdrop, y * 240, 240)
        Next

        Dim limited = ConfigManager.CurrentConfig.EnforceSpriteLimit
        If limited Then Array.Clear(objFetch)

        ' Il bit di copertura OBJ-window viene campionato prima del mosaico
        ' orizzontale del colore. Il mixer delle finestre lo usa senza ricampionarlo.
        For band = 0 To oamBands - 1
            RasterizeSprites(oamSnapshots(band), oamStart(band), oamStart(band + 1), objFetch, limited)
        Next
        BuildWindowMask()
        ApplyObjMosaic()

        ' Dal fondo al primo piano. A parità di priorità, BG0 copre BG1,
        ' BG1 copre BG2 (anche affine in modo 1) e OBJ è davanti ai BG.
        For prio = 3 To 0 Step -1
            RenderTileBG(3, prio)
            RenderAffineBG(3, prio)
            RenderTileBG(2, prio)
            RenderAffineBG(2, prio)
            RenderBitmapMode(prio)
            RenderTileBG(1, prio)
            RenderTileBG(0, prio)
            CompositeSprites(prio)
        Next

        ' Uscita LCD dopo il compositing: blank e scambio del verde non
        ' dipendono dal valore dei registri a fine frame.
        For y = 0 To 159
            If (DISPCNT_Line(y) And &H80) <> 0 Then
                Array.Fill(FramePixels, -1, y * 240, 240)
                Continue For
            End If
            If palCounts(y) <> 0 Then ResolvePaletteLine(y)
            ResolveLineColors(y)
            For pair = y * 120 To y * 120 + 119
                If Not swapGreen(pair) Then Continue For
                Dim i = pair * 2
                Dim delta = (FramePixels(i) Xor FramePixels(i + 1)) And &HFF00
                FramePixels(i) = FramePixels(i) Xor delta
                FramePixels(i + 1) = FramePixels(i + 1) Xor delta
            Next
        Next
    End Sub

    Private Sub PutLayer(pos As Integer, color As UShort, layer As Integer)
        behindPixels(pos) = frontPixels(pos)
        frontPixels(pos) = (layer << 16) Or CInt(color)
    End Sub

    Private Function GBAtoARGB(c As UShort) As Integer
        Dim r = c And &H1F
        Dim g = (c >> 5) And &H1F
        Dim b = (c >> 10) And &H1F

        If ConfigManager.CurrentConfig.ColorCorrection Then
            Dim rL = (r * 13 + g * 2 + b * 1) >> 4
            Dim gL = (r * 1 + g * 13 + b * 2) >> 4
            Dim bL = (r * 2 + g * 2 + b * 12) >> 4
            r = Math.Max(0, Math.Min(31, rL))
            g = Math.Max(0, Math.Min(31, gL))
            b = Math.Max(0, Math.Min(31, bL))
        End If
        
        ' Espansione precisa da 5-bit a 8-bit: (valore * 255) / 31
        ' Ottimizzazione binaria: (x << 3) Or (x >> 2) mappa 31 a 255
        r = (r << 3) Or (r >> 2)
        g = (g << 3) Or (g >> 2)
        b = (b << 3) Or (b >> 2)

        Return &HFF000000UI Or (CUInt(r) << 16) Or (CUInt(g) << 8) Or CUInt(b)
    End Function
End Class