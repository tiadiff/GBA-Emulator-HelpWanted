Partial Public Class GBACore
    ' Il rendering è differito al VBlank, ma la palette può cambiare a ogni riga.
    Private ReadOnly linePalettes(160 * 1024 - 1) As Byte
    Private ReadOnly bgHistory(1) As UShort
    Private ReadOnly blendControl(159) As UShort
    Private ReadOnly blendAlpha(159) As UShort
    Private ReadOnly blendY(159) As UShort

    Private Function LineColor(y As Integer, offset As Integer) As UShort
        Dim address = y * 1024 + offset
        Return CUShort(linePalettes(address) Or (CUShort(linePalettes(address + 1)) << 8))
    End Function

    ' La valutazione OBJ avviene sulla riga precedente. Raggruppiamo le righe
    ' consecutive con la stessa OAM: normalmente basta una copia per frame.
    Private ReadOnly oamSnapshots(159)() As Byte
    Private ReadOnly oamStart(160) As Integer
    Private oamBands As Integer
    Private oamDirty As Boolean

    Private Sub LatchSprites(y As Integer)
        If y = 0 Then oamBands = 0
        If oamBands <> 0 AndAlso Not oamDirty Then Return
        If oamSnapshots(oamBands) Is Nothing Then oamSnapshots(oamBands) = New Byte(1023) {}
        Array.Copy(OAM, oamSnapshots(oamBands), OAM.Length)
        oamStart(oamBands) = y
        oamBands += 1
        oamStart(oamBands) = 160
        oamDirty = False
    End Sub

    Private Sub LatchObjInterval(y As Integer)
        DISPCNT_Line(y) = (DISPCNT_Line(y) And Not &H20US) Or CUShort(IO(0) And &H20)
    End Sub

    Private Sub ResetLineCaches()
        ResetWindowRaster()
        LatchSprites(0)
        Array.Clear(swapGreen)
        For y = 0 To 159
            Array.Copy(PaletteRAM, 0, linePalettes, y * 1024, 1024)
            LatchBlend(y)
            LatchObjInterval(y)
        Next
        bgHistory(0) = ReadIO16(0)
        bgHistory(1) = bgHistory(0)
    End Sub

    Private Function AffineCoordinate(offset As UInteger) As Integer
        ' Riferimento in virgola fissa con segno a 28 bit.
        Return CInt(ReadIO32(offset) << 4) >> 4
    End Function

    Private Sub ReloadBGAffineRegisters()
        BG2InternalX = AffineCoordinate(&H28)
        BG2InternalY = AffineCoordinate(&H2C)
        BG3InternalX = AffineCoordinate(&H38)
        BG3InternalY = AffineCoordinate(&H3C)
    End Sub

    Private Sub UpdateAffineOrigin(offset As Integer)
        ' La scrittura su un asse non ricarica il riferimento dell’altro.
        Select Case offset And Not 3
            Case &H28 : BG2InternalX = AffineCoordinate(&H28)
            Case &H2C : BG2InternalY = AffineCoordinate(&H2C)
            Case &H38 : BG3InternalX = AffineCoordinate(&H38)
            Case &H3C : BG3InternalY = AffineCoordinate(&H3C)
        End Select
    End Sub

    Private Sub LatchAffineOrigins(y As Integer)
        BG2X_Line(y) = BG2InternalX
        BG2Y_Line(y) = BG2InternalY
        BG3X_Line(y) = BG3InternalX
        BG3Y_Line(y) = BG3InternalY
    End Sub

    Private Sub IncrementBGAffineRegisters()
        Dim pb2 = CShort(CUInt(IO(&H22)) Or (CUInt(IO(&H23)) << 8))
        Dim pd2 = CShort(CUInt(IO(&H26)) Or (CUInt(IO(&H27)) << 8))
        BG2InternalX += pb2
        BG2InternalY += pd2

        Dim pb3 = CShort(CUInt(IO(&H32)) Or (CUInt(IO(&H33)) << 8))
        Dim pd3 = CShort(CUInt(IO(&H36)) Or (CUInt(IO(&H37)) << 8))
        BG3InternalX += pb3
        BG3InternalY += pd3
    End Sub

    ' GREEN_SWAP è campionato per coppia di pixel. All’inizio della linea
    ' si predispone il valore di partenza; si aggiorna solo il tratto futuro.
    Private ReadOnly swapGreen(120 * 160 - 1) As Boolean

    Private Sub UpdateGreenSwap()
        If InternalVCount >= 160 OrElse CycleCount >= HBlankStart Then Return
        Dim firstPair = Math.Clamp((CycleCount - 40 + 7) >> 3, 0, 120)
        Array.Fill(swapGreen, (IO(2) And 1) <> 0, InternalVCount * 120 + firstPair, 120 - firstPair)
    End Sub

    Private Sub LatchBlend(y As Integer)
        blendCounts(y) = 0
        blendControl(y) = ReadIO16(&H50UI)
        blendAlpha(y) = ReadIO16(&H52UI)
        blendY(y) = ReadIO16(&H54UI)
    End Sub

    Private Sub SaveLineState(y As Integer)
        LatchBlend(y)
        BG2PA_Line(y) = CShort(CUInt(IO(&H20)) Or (CUInt(IO(&H21)) << 8))
        BG2PB_Line(y) = CShort(CUInt(IO(&H22)) Or (CUInt(IO(&H23)) << 8))
        BG2PC_Line(y) = CShort(CUInt(IO(&H24)) Or (CUInt(IO(&H25)) << 8))
        BG2PD_Line(y) = CShort(CUInt(IO(&H26)) Or (CUInt(IO(&H27)) << 8))

        BG3PA_Line(y) = CShort(CUInt(IO(&H30)) Or (CUInt(IO(&H31)) << 8))
        BG3PB_Line(y) = CShort(CUInt(IO(&H32)) Or (CUInt(IO(&H33)) << 8))
        BG3PC_Line(y) = CShort(CUInt(IO(&H34)) Or (CUInt(IO(&H35)) << 8))
        BG3PD_Line(y) = CShort(CUInt(IO(&H36)) Or (CUInt(IO(&H37)) << 8))

        WIN0H_Line(y) = CUShort(IO(&H40) Or (CUShort(IO(&H41)) << 8))
        WIN1H_Line(y) = CUShort(IO(&H42) Or (CUShort(IO(&H43)) << 8))
        WIN0V_Line(y) = CUShort(IO(&H44) Or (CUShort(IO(&H45)) << 8))
        WIN1V_Line(y) = CUShort(IO(&H46) Or (CUShort(IO(&H47)) << 8))
        WININ_Line(y) = CUShort(IO(&H48) Or (CUShort(IO(&H49)) << 8))
        WINOUT_Line(y) = CUShort(IO(&H4A) Or (CUShort(IO(&H4B)) << 8))
        MOSAIC_Line(y) = CUShort(IO(&H4C) Or (CUShort(IO(&H4D)) << 8))
        Array.Copy(PaletteRAM, 0, linePalettes, y * 1024, 1024)
        ' L'abilitazione BG richiede due linee, la disabilitazione è immediata.
        Dim display = ReadIO16(0)
        Dim effective = display And (&HE0FFUS Or (bgHistory(0) And bgHistory(1) And &HF00US))
        ' Gli OBJ vengono preparati con una riga di anticipo; al rilascio
        ' del forced blank servono due righe per riattivare la pipeline.
        effective = effective Or (display And bgHistory(1) And &H1000US)
        ' Il bit 5 riguarda il fetch OBJ della riga precedente, non il mixer.
        DISPCNT_Line(y) = (effective And Not &H20US) Or (DISPCNT_Line(y) And &H20US) Or
                          ((bgHistory(0) Or bgHistory(1)) And &H80US)
        Array.Fill(swapGreen, (IO(2) And 1) <> 0, y * 120, 120)
        bgHistory(0) = bgHistory(1)
        bgHistory(1) = display
        
        BG0CNT_Line(y) = CUShort(IO(&H8) Or (CUShort(IO(&H9)) << 8))
        BG1CNT_Line(y) = CUShort(IO(&HA) Or (CUShort(IO(&HB)) << 8))
        BG2CNT_Line(y) = CUShort(IO(&HC) Or (CUShort(IO(&HD)) << 8))
        BG3CNT_Line(y) = CUShort(IO(&HE) Or (CUShort(IO(&HF)) << 8))
        BG0HOFS_Line(y) = CUShort(IO(&H10) Or (CUShort(IO(&H11)) << 8)) And 511US
        BG0VOFS_Line(y) = CUShort(IO(&H12) Or (CUShort(IO(&H13)) << 8)) And 511US
        BG1HOFS_Line(y) = CUShort(IO(&H14) Or (CUShort(IO(&H15)) << 8)) And 511US
        BG1VOFS_Line(y) = CUShort(IO(&H16) Or (CUShort(IO(&H17)) << 8)) And 511US
        BG2HOFS_Line(y) = CUShort(IO(&H18) Or (CUShort(IO(&H19)) << 8)) And 511US
        BG2VOFS_Line(y) = CUShort(IO(&H1A) Or (CUShort(IO(&H1B)) << 8)) And 511US
        BG3HOFS_Line(y) = CUShort(IO(&H1C) Or (CUShort(IO(&H1D)) << 8)) And 511US
        BG3VOFS_Line(y) = CUShort(IO(&H1E) Or (CUShort(IO(&H1F)) << 8)) And 511US
    End Sub
End Class
