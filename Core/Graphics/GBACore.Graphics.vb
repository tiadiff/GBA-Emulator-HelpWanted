Imports System.Drawing
Imports System.Runtime.InteropServices

Partial Public Class GBACore
    Public FramePixels(38399) As Integer
    Private WinMaskCache(38399) As Byte
    Private ObjWinPixelsCache(38399) As Boolean
    Private SpriteVisibleMask(127, 159) As Boolean
    Private ReadOnly objPaletteOffset(38399) As UShort
    Private ReadOnly objAttributes(38399) As Byte

    ' Colore BGR555 nei 15 bit bassi, maschera di livello nei bit 16..21.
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
        Array.Clear(objPaletteOffset)
        Array.Clear(objAttributes)
        Array.Clear(ObjWinPixelsCache)
        Array.Clear(behindPixels)

        ' Disegna il colore di sfondo (Backdrop) - Colore 0 della Palette
        For y As Integer = 0 To 159
            Dim backdrop = (LayerBackdrop << 16) Or (CInt(LineColor(y, 0)) And &H7FFF)
            Array.Fill(frontPixels, backdrop, y * 240, 240)
        Next

        If ConfigManager.CurrentConfig.EnforceSpriteLimit Then
            Array.Clear(SpriteVisibleMask)
            For band = 0 To oamBands - 1
                EvaluateSpriteLimits(oamSnapshots(band), oamStart(band), oamStart(band + 1))
            Next
        End If

        ' Il bit di copertura OBJ-window viene campionato prima del mosaico
        ' orizzontale del colore. Il mixer delle finestre lo usa senza ricampionarlo.
        For band = 0 To oamBands - 1
            RasterizeSprites(oamSnapshots(band), oamStart(band), oamStart(band + 1))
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
        frontPixels(pos) = (layer << 16) Or (CInt(color) And &H7FFF)
    End Sub

    Private Shared Function Blend555(a As Integer, b As Integer, eva As Integer, evb As Integer) As Integer
        Dim r = Math.Min(31, (((a And 31) * eva) + ((b And 31) * evb)) >> 4)
        Dim g = Math.Min(31, ((((a >> 5) And 31) * eva) + (((b >> 5) And 31) * evb)) >> 4)
        Dim blue = Math.Min(31, ((((a >> 10) And 31) * eva) + (((b >> 10) And 31) * evb)) >> 4)
        Return r Or (g << 5) Or (blue << 10)
    End Function

    Private Shared Function Fade555(color As Integer, evy As Integer, lighten As Boolean) As Integer
        Dim distance = If(lighten, color Xor &H7FFF, color)
        Dim dr = ((distance And 31) * evy) >> 4
        Dim dg = (((distance >> 5) And 31) * evy) >> 4
        Dim db = ((distance >> 10) * evy) >> 4
        Dim delta = dr Or (dg << 5) Or (db << 10)
        Return If(lighten, color + delta, color - delta)
    End Function

    Private Sub ResolveLineColors(y As Integer)
        Dim ctrl As Integer = blendControl(y)
        Dim mode = (ctrl >> 6) And 3
        Dim first = ctrl And 63
        Dim second = (ctrl >> 8) And 63
        Dim eva = Math.Min(16, CInt(blendAlpha(y)) And 31)
        Dim evb = Math.Min(16, (CInt(blendAlpha(y)) >> 8) And 31)
        Dim evy = Math.Min(16, CInt(blendY(y)) And 31)
        For pos = y * 240 To y * 240 + 239
            Dim top = frontPixels(pos)
            Dim color = top And &H7FFF
            If ctrl <> 0 Then
                Dim layer = top >> 16
                Dim lower = behindPixels(pos)
                Dim secondVisible = ((lower >> 16) And second) <> 0
                ' L'alpha forzato di un OBJ semitrasparente precede il permesso
                ' SFX della finestra. Occorre comunque il secondo target visibile.
                If (layer And SemiTransparent) <> 0 AndAlso secondVisible Then
                    color = Blend555(color, lower, eva, evb)
                ElseIf (WinMaskCache(pos) And 32) <> 0 AndAlso (layer And first) <> 0 Then
                    If mode = 1 AndAlso secondVisible Then
                        color = Blend555(color, lower, eva, evb)
                    ElseIf mode >= 2 Then
                        color = Fade555(color, evy, mode = 2)
                    End If
                End If
            End If
            ' Espansione RGB ed eventuale correzione cromatica solo dopo il mixer.
            FramePixels(pos) = GBAtoARGB(CUShort(color))
        Next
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