Imports System.Drawing
Imports System.Runtime.InteropServices

Partial Public Class GBACore
    Private Sub EvaluateSpriteLimits(spriteMemory As Byte(), firstLine As Integer, endLine As Integer)
        Dim cyclesPerLine(159) As Integer

        Dim sprSizes(,,) As Integer = {
            {{8, 8}, {16, 16}, {32, 32}, {64, 64}},   
            {{16, 8}, {32, 8}, {32, 16}, {64, 32}},   
            {{8, 16}, {8, 32}, {16, 32}, {32, 64}}    
        }
        
        For i = 0 To 127
            
            Dim addr = i * 8
            Dim a0 = CUShort(spriteMemory(addr) Or (CUShort(spriteMemory(addr + 1)) << 8))
            Dim a1 = CUShort(spriteMemory(addr + 2) Or (CUShort(spriteMemory(addr + 3)) << 8))
            
            Dim isAffine = (a0 And &H100) <> 0
            Dim isDouble = isAffine AndAlso (a0 And &H200) <> 0
            Dim objDisable = Not isAffine AndAlso (a0 And &H200) <> 0
            
            ' Stima per oggetto intero, non pipeline OAM ciclo per ciclo. Uno
            ' slot disabilitato non preleva i pixel della sua larghezza nominale.
            If objDisable Then Continue For

            Dim shape = (a0 >> 14) And 3
            Dim size = (a1 >> 14) And 3
            If shape = 3 Then Continue For
            
            Dim w = sprSizes(shape, size, 0)
            Dim h = sprSizes(shape, size, 1)
            
            Dim drawW = If(isDouble, w * 2, w)
            Dim drawH = If(isDouble, h * 2, h)
            
            Dim objY = a0 And &HFF
            Dim reqCycles As Integer = If(Not isAffine, drawW, 10 + drawW * 2)

            For py = 0 To drawH - 1
                Dim yD = (objY + py) And 255
                If yD < firstLine OrElse yD >= endLine Then Continue For

                Dim maxCycles = If((DISPCNT_Line(yD) And &H20) <> 0, 954, 1210)
                If cyclesPerLine(yD) + reqCycles <= maxCycles Then
                    cyclesPerLine(yD) += reqCycles
                    SpriteVisibleMask(i, yD) = True
                End If
            Next
        Next
    End Sub

    Private Sub RasterizeSprites(spriteMemory As Byte(), firstLine As Integer, endLine As Integer)
        Dim sprSizes(,,) As Integer = {
            {{8, 8}, {16, 16}, {32, 32}, {64, 64}},
            {{16, 8}, {32, 8}, {32, 16}, {64, 32}},
            {{8, 16}, {8, 32}, {16, 32}, {32, 64}}
        }

        ' L'OAM è esaminata dal primo oggetto all'ultimo. A pari priorità
        ' resta il primo colore; persino un texel trasparente di priorità più
        ' alta può cambiare la priorità del colore già presente.
        For i = 0 To 127
            Dim addr = i * 8
            Dim a0 = CUShort(spriteMemory(addr) Or (CUShort(spriteMemory(addr + 1)) << 8))
            Dim a1 = CUShort(spriteMemory(addr + 2) Or (CUShort(spriteMemory(addr + 3)) << 8))
            Dim a2 = CUShort(spriteMemory(addr + 4) Or (CUShort(spriteMemory(addr + 5)) << 8))

            Dim isAffine = (a0 And &H100) <> 0
            Dim isDouble = isAffine AndAlso (a0 And &H200) <> 0
            Dim objDisable = Not isAffine AndAlso (a0 And &H200) <> 0
            If objDisable Then Continue For

            Dim objMode = (a0 >> 10) And 3
            If objMode = 3 Then Continue For
            Dim windowObject = objMode = 2

            Dim sprPrio = (a2 >> 10) And 3

            Dim y = a0 And &HFF
            Dim x = a1 And &H1FF : If x >= 256 Then x -= 512

            Dim tile = a2 And &H3FF
            Dim pal = (a2 >> 12) And &HF
            Dim is8bpp = (a0 And &H2000) <> 0
            
            Dim hFlip = Not isAffine AndAlso (a1 And &H1000) <> 0
            Dim vFlip = Not isAffine AndAlso (a1 And &H2000) <> 0
            Dim objMosaic = Not windowObject AndAlso (a0 And &H1000) <> 0
            Dim attributes = CByte(sprPrio Or If(objMosaic, 4, 0))

            Dim shape = (a0 >> 14) And 3
            Dim size = (a1 >> 14) And 3
            If shape = 3 Then Continue For

            Dim w = sprSizes(shape, size, 0)
            Dim h = sprSizes(shape, size, 1)

            Dim drawW = If(isDouble, w * 2, w)
            Dim drawH = If(isDouble, h * 2, h)

            Dim pa = 256, pb = 0, pc = 0, pd = 256
            If isAffine Then
                Dim paramIdx = (a1 >> 9) And 31
                Dim pBase = paramIdx * 32
                pa = CShort(spriteMemory(pBase + 6) Or (CUShort(spriteMemory(pBase + 7)) << 8))
                pb = CShort(spriteMemory(pBase + 14) Or (CUShort(spriteMemory(pBase + 15)) << 8))
                pc = CShort(spriteMemory(pBase + 22) Or (CUShort(spriteMemory(pBase + 23)) << 8))
                pd = CShort(spriteMemory(pBase + 30) Or (CUShort(spriteMemory(pBase + 31)) << 8))
            End If

            For py = 0 To drawH - 1
                Dim yD = (y + py) And 255
                If yD < firstLine OrElse yD >= endLine Then Continue For
                
                If ConfigManager.CurrentConfig.EnforceSpriteLimit AndAlso Not SpriteVisibleMask(i, yD) Then Continue For
                Dim dispCntLine = DISPCNT_Line(yD)
                If (dispCntLine And &H1000) = 0 Then Continue For
                
                Dim bgMode = dispCntLine And 7
                If bgMode >= 3 AndAlso tile < 512 Then Continue For
                
                Dim is1DMapping = (dispCntLine And &H40) <> 0
                Dim currentTile = tile
                If is8bpp AndAlso Not is1DMapping Then currentTile = currentTile And Not 1

                Dim objMosV = 1
                If objMosaic Then
                    Dim mosReg = MOSAIC_Line(yD)
                    objMosV = ((mosReg >> 12) And &HF) + 1
                End If

                Dim m_py = If(objMosaic, Math.Max(0, py - (yD Mod objMosV)), py)

                For px = 0 To drawW - 1
                    Dim xD = x + px
                    If xD < 0 Or xD >= 240 Then Continue For
                    
                    Dim srcX As Integer, srcY As Integer
                    If isAffine Then
                        Dim rx = px - (drawW \ 2)
                        Dim ry = m_py - (drawH \ 2)
                        
                        srcX = (pa * rx + pb * ry) >> 8
                        srcY = (pc * rx + pd * ry) >> 8
                        
                        srcX += (w \ 2)
                        srcY += (h \ 2)
                        
                        If srcX < 0 OrElse srcX >= w OrElse srcY < 0 OrElse srcY >= h Then Continue For
                    Else
                        srcX = If(hFlip, w - 1 - px, px)
                        srcY = If(vFlip, h - 1 - m_py, m_py)
                    End If

                    Dim tx = srcX Mod 8
                    Dim ty = srcY Mod 8
                    
                    Dim tOff As Integer
                    If is1DMapping Then
                        Dim tileX = srcX \ 8
                        Dim tileY = srcY \ 8
                        tOff = currentTile + (tileY * (w \ 8) + tileX) * If(is8bpp, 2, 1)
                    Else
                        ' La coordinata X nella pagina 2D si avvolge a 32 unità
                        ' senza trascinarsi nella riga di tile successiva.
                        Dim rowBase = (currentTile + (srcY \ 8) * 32) And &H3E0
                        Dim column = (currentTile + (srcX \ 8) * If(is8bpp, 2, 1)) And 31
                        tOff = rowBase Or column
                    End If

                    Dim c As Integer
                    If is8bpp Then
                        Dim vramAddr = &H10000 + (((tOff * 32) + (ty * 8) + tx) And &H7FFF)
                        c = VRAM(vramAddr)
                    Else
                        Dim vramAddr = &H10000 + (((tOff * 32) + (ty * 4) + (tx \ 2)) And &H7FFF)
                        Dim b = VRAM(vramAddr)
                        c = If((tx Mod 2) = 0, b And &HF, (b >> 4) And &HF)
                    End If

                    Dim pixelIdx = yD * 240 + xD
                    If windowObject AndAlso c <> 0 Then
                        ' Un texel opaco della maschera NON sostituisce né il
                        ' colore né la priorità dello sprite visibile.
                        ObjWinPixelsCache(pixelIdx) = True
                    ElseIf objPaletteOffset(pixelIdx) = 0 OrElse sprPrio < (objAttributes(pixelIdx) And 3) Then
                        If c = 0 Then
                            ' Colore e alpha sopravvivono; priorità e mosaico no.
                            objAttributes(pixelIdx) = CByte((objAttributes(pixelIdx) And 8) Or attributes)
                        Else
                            objPaletteOffset(pixelIdx) = CUShort(512 + If(is8bpp, c, pal * 16 + c) * 2)
                            objAttributes(pixelIdx) = CByte(attributes Or If(objMode = 1, 8, 0))
                        End If
                    End If
                Next
            Next
        Next
    End Sub

    ' Il mosaico orizzontale è applicato all’uscita OBJ, non ai singoli
    ' tile: due sprite adiacenti possono condividere lo stesso campione.
    Private Sub ApplyObjMosaic()
        For y = 0 To 159
            Dim width = ((MOSAIC_Line(y) >> 8) And 15) + 1
            If width = 1 Then Continue For
            Dim sample = -1
            For x = 0 To 239
                Dim pos = y * 240 + x
                Dim attrs = objAttributes(pos)
                If (attrs And 4) = 0 Then
                    sample = -1
                ElseIf sample < 0 OrElse (x Mod width) = 0 OrElse (attrs And 3) < (objAttributes(sample) And 3) Then
                    sample = pos
                Else
                    objPaletteOffset(pos) = objPaletteOffset(sample)
                    objAttributes(pos) = objAttributes(sample)
                End If
            Next
        Next
    End Sub

    Private Sub CompositeSprites(priority As Integer)
        For y = 0 To 159
            If (DISPCNT_Line(y) And &H1000) = 0 Then Continue For
            For pos = y * 240 To y * 240 + 239
                Dim color = objPaletteOffset(pos)
                If color = 0 OrElse (objAttributes(pos) And 3) <> priority Then Continue For
                If (WinMaskCache(pos) And &H10) <> 0 Then
                    Dim layer = LayerObj Or If((objAttributes(pos) And 8) <> 0, SemiTransparent, 0)
                    PutLayer(pos, LineColor(y, color), layer)
                End If
            Next
        Next
    End Sub
End Class
