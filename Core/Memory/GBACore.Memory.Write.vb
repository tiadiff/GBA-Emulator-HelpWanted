Partial Public Class GBACore
    Private Sub InternalWrite32(address As UInteger, value As UInteger)
        If (address >> 25) = 7 Then
            InternalWrite8(address, CByte(value >> CInt((address And 3UI) * 8UI)))
            Return
        End If
        address = address And Not 3UI
        Dim b0 = CByte(value And &HFF) : Dim b1 = CByte((value >> 8) And &HFF)
        Dim b2 = CByte((value >> 16) And &HFF) : Dim b3 = CByte((value >> 24) And &HFF)
        Select Case address >> 24
            Case &H2 : Dim a = CInt(address And &H3FFFF) : WRAM(a) = b0 : WRAM(a + 1) = b1 : WRAM(a + 2) = b2 : WRAM(a + 3) = b3
            Case &H3 : Dim a = CInt(address And &H7FFF) : IRAM(a) = b0 : IRAM(a + 1) = b1 : IRAM(a + 2) = b2 : IRAM(a + 3) = b3
            Case &H4
                Dim ioOff = CInt(address And &HFFFFFFUI)
                If ioOff = &HA0 Then
                    If APU IsNot Nothing Then APU.PushFIFOA(value)
                    Return
                ElseIf ioOff = &HA4 Then
                    If APU IsNot Nothing Then APU.PushFIFOB(value)
                    Return
                End If
                Write16(address, CUShort(value And &HFFFFUI))
                Write16(address + 2UI, CUShort(value >> 16))
            Case &H5
                Dim a = CInt(address And &H3FCUI)
                StorePaletteHalf(a, CUShort(value And &HFFFFUI))
                StorePaletteHalf(a + 2, CUShort(value >> 16))
            Case &H6
                Dim a = VideoAddress(address)
                If a < 0 Then Return
                VRAM(a) = b0 : VRAM(a + 1) = b1 : VRAM(a + 2) = b2 : VRAM(a + 3) = b3
            Case &H8, &HA, &HC
                Dim offset = CInt(address And &H1FFFFFFUI)
                WriteGpio(offset, CUShort(value And &HFFFFUI))
                WriteGpio(offset + 2, CUShort(value >> 16))
            Case &H7 : Dim a = CInt(address And &H3FF) : oamDirty = True : OAM(a) = b0 : OAM(a + 1) = b1 : OAM(a + 2) = b2 : OAM(a + 3) = b3
        End Select
    End Sub

    Public Sub Write32(address As UInteger, value As UInteger)
        OpenBus = value
        InternalWrite32(address, value)
    End Sub

    ' NRxx sono registri a 8 bit accoppiati sul bus a 16 bit. Non passare
    ' il bit di trigger come parte della frequenza, né rigiocarlo su STRB.
    Private Sub WriteSoundControl(off As Integer, value As UShort, writeLow As Boolean)
        Dim lo = CByte(value And &HFFUS)
        Dim hi = CByte(value >> 8)
        If APU IsNot Nothing Then
            Select Case off
                Case &H60
                    APU.Pulse1.NR10 = lo And &H7F
                Case &H62, &H68
                    Dim channel = If(off = &H62, APU.Pulse1, APU.Pulse2)
                    channel.NR11 = lo
                    channel.NR12 = hi
                    If writeLow Then channel.ReloadLength()
                    If (hi And &HF8) = 0 Then channel.Enable = False
                Case &H64
                    APU.Pulse1.WritePeriod(value)
                Case &H6C
                    APU.Pulse2.WritePeriod(value)
                Case &H70
                    APU.Wave.NR30 = lo And &HE0
                    If (lo And &H80) = 0 Then APU.Wave.Enable = False
                Case &H72
                    APU.Wave.NR31 = lo
                    APU.Wave.NR32 = hi
                    If writeLow Then APU.Wave.ReloadLength()
                Case &H74
                    APU.Wave.WritePeriod(value)
                Case &H78
                    APU.Noise.NR41 = lo
                    APU.Noise.NR42 = hi
                    If writeLow Then APU.Noise.ReloadLength()
                    If (hi And &HF8) = 0 Then APU.Noise.Enable = False
                Case &H7C
                    APU.Noise.NR43 = lo
                    APU.Noise.NR44 = hi And &H40
                    If (hi And &H80) <> 0 AndAlso (APU.Noise.NR42 And &HF8) <> 0 Then APU.Noise.Trigger()
                Case &H80
                    APU.SOUNDCNT_L = value And &HFF77US
                Case &H82
                    If (value And &H800US) <> 0 Then APU.ResetFIFOA()
                    If (value And &H8000US) <> 0 Then APU.ResetFIFOB()
                    APU.SOUNDCNT_H = value And &H770FUS
                Case &H84
                    If (APU.SOUNDCNT_X And &H80US) <> 0 AndAlso (lo And &H80) = 0 Then
                        APU.ResetPSGRegisters()
                        Array.Clear(IO, &H60, &H22)
                    End If
                    APU.SOUNDCNT_X = value And &H80US
                Case &H88
                    APU.SOUNDBIAS = value And &HC3FEUS
            End Select
        End If
        Select Case off
            Case &H64, &H6C, &H74, &H7C
                hi = hi And &H7F
            Case &H82
                hi = hi And &H77
        End Select
        IO(off) = lo
        IO(off + 1) = hi
    End Sub

    Private Sub InternalWrite16(address As UInteger, value As UShort)
        If (address >> 25) = 7 Then
            InternalWrite8(address, CByte(value >> CInt((address And 1UI) * 8UI)))
            Return
        End If
        address = address And Not 1UI
        Dim b0 = CByte(value And &HFF) : Dim b1 = CByte((value >> 8) And &HFF)
        Select Case address >> 24
            Case &H4
                Dim ioOff = CInt(address And &HFFFF)
                If ioOff = &H800 Then
                    MemCtrl = (MemCtrl And &HFFFF0000UI) Or value
                    Return
                End If
                If ioOff = &H802 Then
                    MemCtrl = (MemCtrl And &HFFFFUI) Or (CUInt(value) << 16)
                    Return
                End If

                Dim off = CInt(address And &HFFFFFFUI)
                If off >= IO.Length Then Return
                If IsJoyRegister(off) Then
                    WriteJoyByte(off, b0)
                    WriteJoyByte(off + 1, b1)
                    Return
                End If
                If off = &H130 Then Return ' KEYINPUT è di sola lettura.
                If off >= &H120 AndAlso off <= &H126 AndAlso InMultiplayer() Then Return ' SIOMULTI0–3: ricezione.
                If off = &H12A AndAlso uart IsNot Nothing AndAlso InUartMode() Then
                    WriteUartData(CByte(value And &HFFUS))
                    Return
                End If
                If off = &H12A AndAlso HasNormalLead() AndAlso InNormalMode() AndAlso NormalWidth() = 8 Then
                    StoreSio(&H12A, CUShort(value And &HFFUS))
                    Return
                End If
                If off = &H128 Then
                    WriteSioControl(value)
                    Return
                End If
                If off = &H132 Then
                    WriteKeyControl(value)
                    Return
                End If
                If off = &H134 Then
                    WriteLinkControl(value)
                    Return
                End If
                If off = &H136 Then Return ' Metà alta non collegata.
                If off = &H204 Then
                    WaitCnt = value And &H5FFFUS
                    BreakFetchSequence()
                    Return
                End If
                If off = &H300 Then
                    ' POSTFLG è impostabile una sola volta; HALTCNT è riservato al BIOS.
                    If ExePC < &H4000 Then
                        IO(&H300) = IO(&H300) Or (b0 And 1)
                        WritePowerControl(b1)
                    End If
                    Return
                End If
                If off = &H202 Then
                    Dim cur = Read16(&H4000202)
                    Dim n = cur And Not value
                    IO(off) = CByte(n And &HFF) : IO(off + 1) = CByte((n >> 8) And &HFF)
                    Return
                End If
                If off >= &H100 AndAlso off <= &H10E Then
                    QueueTimerWrite(off, value)
                    Return
                End If
                If off >= &H60 AndAlso off <= &H88 Then
                    WriteSoundControl(off, value, True)
                    Return
                End If
                If off >= &HA0 AndAlso off < &HA8 Then
                    If APU IsNot Nothing Then APU.PushFIFO(off >= &HA4, value, 2)
                    Return
                End If
                If off >= &H90 AndAlso off <= &H9F Then
                    If APU IsNot Nothing Then
                        APU.Wave.WriteRAM(off - &H90, b0)
                        APU.Wave.WriteRAM(off - &H90 + 1, b1)
                    End If
                End If

                If off < IO.Length - 1 Then
                    Dim oldVal = CUShort(IO(off) Or (CUShort(IO(off + 1)) << 8))
                    If oldVal <> value AndAlso ((off >= &H40 AndAlso off <= &H4A) OrElse
                        (off = 0 AndAlso ((oldVal Xor value) And &HF000US) <> 0)) Then SyncWindowRaster(CycleCount)
                    IO(off) = b0 : IO(off + 1) = b1
                    If off >= &H50 AndAlso off <= &H54 AndAlso oldVal <> value Then UpdateBlendRaster()
                    CheckDMA(off, value, oldVal)
                    If off >= &H28 AndAlso off < &H40 Then UpdateAffineOrigin(off)
                    If off = 2 AndAlso ((oldVal Xor value) And 1) <> 0 Then UpdateGreenSwap()
                End If
            Case &H2 : Dim a = CInt(address And &H3FFFF) : WRAM(a) = b0 : WRAM(a + 1) = b1
            Case &H3 : Dim a = CInt(address And &H7FFF) : IRAM(a) = b0 : IRAM(a + 1) = b1
            Case &H5 : StorePaletteHalf(CInt(address And &H3FEUI), value)
            Case &H6
                Dim a = VideoAddress(address)
                If a < 0 Then Return
                VRAM(a) = b0 : VRAM(a + 1) = b1
            Case &H8, &HA, &HC
                WriteGpio(CInt(address And &H1FFFFFFUI), value)
            Case &H7 : Dim a = CInt(address And &H3FF) : oamDirty = True : OAM(a) = b0 : OAM(a + 1) = b1
        End Select
    End Sub

    Public Sub Write16(address As UInteger, value As UShort)
        OpenBus = CUInt(value) Or (CUInt(value) << 16)
        InternalWrite16(address, value)
    End Sub

    Private Sub InternalWrite8(address As UInteger, value As Byte)
        Select Case address >> 24
            Case &H2 : WRAM(CInt(address And &H3FFFF)) = value
            Case &H3 : IRAM(CInt(address And &H7FFF)) = value
            Case &H4
                Dim ioOff = CInt(address And &HFFFF)
                If ioOff >= &H800 AndAlso ioOff <= &H803 Then
                    Dim shift = (ioOff And 3) * 8
                    MemCtrl = (MemCtrl And Not (255UI << shift)) Or (CUInt(value) << shift)
                    Return
                End If
                Dim off = CInt(address And &HFFFFFFUI)
                If off >= IO.Length Then Return
                If IsJoyRegister(off) Then
                    WriteJoyByte(off, value)
                    Return
                End If
                If off = &H130 OrElse off = &H131 Then Return
                If off >= &H120 AndAlso off <= &H127 AndAlso InMultiplayer() Then Return
                If (off And Not 1) = &H12A AndAlso uart IsNot Nothing AndAlso InUartMode() Then
                    If off = &H12A Then WriteUartData(value)
                    Return
                End If
                If off = &H12B AndAlso HasNormalLead() AndAlso InNormalMode() AndAlso NormalWidth() = 8 Then Return
                If off = &H128 OrElse off = &H129 Then
                    Dim latch = ReadIO16(&H128)
                    Dim merged = If(off = &H128, (latch And &HFF00US) Or value, (latch And &HFFUS) Or (CUShort(value) << 8))
                    WriteSioControl(merged, strobeStart:=(off = &H128))
                    Return
                End If
                If off = &H134 OrElse off = &H135 Then
                    ' Accoppiare alla metà del latch, non ai livelli degli ingressi.
                    Dim latch = ReadIO16(&H134)
                    Dim merged = If(off = &H134, (latch And &HFF00US) Or value,
                                    (latch And &HFFUS) Or (CUShort(value) << 8))
                    WriteLinkControl(merged)
                    Return
                End If
                If off = &H136 OrElse off = &H137 Then Return
                If (off And Not 1) = &H132 Then
                    Dim old = ReadIO16(&H132)
                    Dim pair = If((off And 1) = 0, (old And &HFF00US) Or CUShort(value),
                                  (old And &HFFUS) Or (CUShort(value) << 8))
                    WriteKeyControl(pair)
                    Return
                End If
                If (off And Not 1) = &H204 OrElse (off >= &H100 AndAlso off <= &H10F) Then
                    Dim prev As UShort = WaitCnt
                    If off < &H110 Then
                        Dim i = (off - &H100) \ 4
                        prev = If((off And 2) = 0, TM_Reload(i), TM_Control(i))
                    End If
                    Dim combined = If((off And 1) = 0, (prev And &HFF00US) Or value,
                                      (prev And &HFFUS) Or (CUShort(value) << 8))
                    InternalWrite16(address, CUShort(combined))
                    Return
                End If
                If off = &H202 OrElse off = &H203 Then
                    ' IF: scrivere uno riconosce il singolo interrupt anche con STRB.
                    IO(off) = IO(off) And Not value
                    Return
                End If
                If off = &H300 OrElse off = &H301 Then
                    If ExePC >= &H4000 Then Return
                    If off = &H300 Then
                        IO(off) = IO(off) Or (value And 1)
                    Else
                        WritePowerControl(value)
                    End If
                    Return
                End If

                If off >= &H60 AndAlso off <= &H89 Then
                    Dim even = off And Not 1
                    Dim low = (even = off)
                    Dim pair = If(low, CUShort(value) Or (CUShort(IO(even + 1)) << 8),
                                  CUShort(IO(even)) Or (CUShort(value) << 8))
                    WriteSoundControl(even, pair, low)
                    Return
                End If
                If off >= &HA0 AndAlso off < &HA8 Then
                    If APU IsNot Nothing Then APU.PushFIFO(off >= &HA4, value, 1)
                    Return
                End If
                If off >= &H90 AndAlso off <= &H9F Then
                    If APU IsNot Nothing Then APU.Wave.WriteRAM(off - &H90, value)
                End If

                If IO(off) <> value AndAlso ((off >= &H40 AndAlso off <= &H4B) OrElse
                    (off = 1 AndAlso ((IO(off) Xor value) And &HF0) <> 0)) Then SyncWindowRaster(CycleCount)
                IO(off) = value
                If off >= &H50 AndAlso off <= &H55 Then UpdateBlendRaster()
                If off >= &H28 AndAlso off < &H40 Then UpdateAffineOrigin(off)
                If off = 2 Then UpdateGreenSwap()
            Case &H5
                StorePaletteHalf(CInt(address And &H3FEUI), CUShort(CUInt(value) * &H101UI))
            Case &H6
                Dim a = VideoAddress(address)
                If a < 0 Then Return

                Dim bgMode = IO(0) And 7
                Dim objVramBase = If(bgMode >= 3, &H14000, &H10000)
                If a >= objVramBase Then Return ' Scritture 8-bit su OBJ VRAM vengono ignorate

                a = a And Not 1
                VRAM(a) = value : VRAM(a + 1) = value
            Case &H7 : Return ' Scritture 8-bit su OAM vengono ignorate
            Case &HE, &HF
                Dim a = CInt(address And &HFFFF)
                If CartBackupType = BackupMediaType.SRAM Then
                    SRAM(a And &H7FFF) = value
                    BatteryModified = True
                ElseIf CartBackupType = BackupMediaType.FLASH OrElse CartBackupType = BackupMediaType.FLASH512 OrElse CartBackupType = BackupMediaType.FLASH1M Then
                    ' Il ciclo successivo a PROGRAM è sempre un dato, anche se vale 30h o AAh.
                    If FlashState = 7 Then
                        FlashData(a + (FlashBank * &H10000)) = value
                        FlashState = 0
                        BatteryModified = True
                    ElseIf a = &H5555 AndAlso value = &HAA Then
                        If FlashState = 0 OrElse FlashState = 3 Then FlashState = 1
                        If FlashState = 4 Then FlashState = 5
                    ElseIf a = &H2AAA AndAlso value = &H55 Then
                        If FlashState = 1 Then FlashState = 2
                        If FlashState = 5 Then FlashState = 6
                    ElseIf a = &H5555 AndAlso value = &H90 Then
                        If FlashState = 2 Then FlashState = 3
                    ElseIf a = &H5555 AndAlso value = &HF0 Then
                        FlashState = 0
                    ElseIf a = &H5555 AndAlso value = &H80 Then
                        If FlashState = 2 Then FlashState = 4
                    ElseIf a = &H5555 AndAlso value = &H10 Then
                        If FlashState = 6 Then
                            For i As Integer = 0 To FlashData.Length - 1 : FlashData(i) = &HFF : Next
                            FlashState = 0
                            BatteryModified = True
                        End If
                    ElseIf value = &H30 Then
                        If FlashState = 6 Then
                            Dim sec = (a And &HF000) Or (FlashBank * &H10000)
                            For i As Integer = 0 To &HFFF : FlashData(sec + i) = &HFF : Next
                            FlashState = 0
                            BatteryModified = True
                        End If
                    ElseIf a = &H5555 AndAlso value = &HA0 Then
                        If FlashState = 2 Then FlashState = 7
                    ElseIf a = &H5555 AndAlso value = &HB0 Then
                        If FlashState = 2 Then FlashState = 8
                    ElseIf a = 0 AndAlso FlashState = 8 Then
                        FlashBank = value And 1
                        FlashState = 0
                    Else
                        FlashState = 0
                    End If
                End If
        End Select
    End Sub
    Public Sub Write8(address As UInteger, value As Byte)
        OpenBus = CUInt(value) Or (CUInt(value) << 8) Or (CUInt(value) << 16) Or (CUInt(value) << 24)
        InternalWrite8(address, value)
    End Sub
End Class
