Partial Public Class GBACore
    ' La pipeline ARM7 presenta sul bus l'opcode in prefetch, non l'ultimo registro I/O letto.
    ' Ricostruiamo il valore solo per accessi non mappati, senza alterare lo stato del bus.
    Private Function PrefetchBus() As UInteger
        If dmaOnBus Then Return OpenBus
        Dim pc = ExePC + If(ThumbMode, 4UI, 8UI)
        Dim region = pc >> 24
        If region = 1 OrElse region = 4 OrElse region > &HD OrElse
            (region = 0 AndAlso pc >= &H4000) Then Return OpenBus
        If Not ThumbMode OrElse region = 0 OrElse region = 7 Then
            Return InternalRead32(pc And Not 3UI)
        End If

        Dim opcode As UInteger = InternalRead16(pc)
        If region = 3 Then
            ' In IWRAM la metà opposta normalmente contiene il prefetch precedente.
            Dim previous As UInteger = InternalRead16(pc - 2UI)
            If (pc And 2UI) = 0 Then Return opcode Or (previous << 16)
            Return previous Or (opcode << 16)
        End If
        Return opcode Or (opcode << 16)
    End Function

    Private Function OpenHalfword(address As UInteger) As UShort
        Return CUShort(PrefetchBus() >> CInt((address And 2UI) * 8UI))
    End Function

    ' In modo bitmap l’area 18000h..1BFFFh non raggiunge il banco OBJ:
    ' lo spazio 10000h..13FFFh è riservato alla pagina video BG.
    Private Function VideoAddress(address As UInteger) As Integer
        Dim offset = CInt(address And &H1FFFFUI)
        If offset < &H18000 Then Return offset
        Dim mode = IO(0) And 7
        If offset < &H1C000 AndAlso mode >= 3 AndAlso mode <= 5 Then Return -1
        Return offset - &H8000
    End Function

    Private Function InternalRead32(address As UInteger, Optional consume As Boolean = False) As UInteger
        Dim align = CInt(address And 3)
        Dim baseAddr = address And Not 3UI
        Dim val As UInteger

        Select Case baseAddr >> 24
            Case &H0
                If address < BIOS.Length Then
                    val = If(ExePC >= &H4000, biosLatch, BitConverter.ToUInt32(BIOS, CInt(baseAddr)))
                Else
                    val = PrefetchBus()
                End If
            Case &H2 : Dim a = CInt(baseAddr And &H3FFFF) : val = CUInt(WRAM(a)) Or (CUInt(WRAM(a + 1)) << 8) Or (CUInt(WRAM(a + 2)) << 16) Or (CUInt(WRAM(a + 3)) << 24)
            Case &H3 : Dim a = CInt(baseAddr And &H7FFF) : val = CUInt(IRAM(a)) Or (CUInt(IRAM(a + 1)) << 8) Or (CUInt(IRAM(a + 2)) << 16) Or (CUInt(IRAM(a + 3)) << 24)
            Case &H4 : val = CUInt(InternalRead16(baseAddr, consume)) Or (CUInt(InternalRead16(baseAddr + 2, consume)) << 16)
            Case &H5 : Dim a = CInt(baseAddr And &H3FF) : val = CUInt(PaletteRAM(a)) Or (CUInt(PaletteRAM(a + 1)) << 8) Or (CUInt(PaletteRAM(a + 2)) << 16) Or (CUInt(PaletteRAM(a + 3)) << 24)
            Case &H6
                Dim a = VideoAddress(baseAddr)
                If a < 0 Then Return 0
                val = CUInt(VRAM(a)) Or (CUInt(VRAM(a + 1)) << 8) Or (CUInt(VRAM(a + 2)) << 16) Or (CUInt(VRAM(a + 3)) << 24)
            Case &H7 : Dim a = CInt(baseAddr And &H3FF) : val = CUInt(OAM(a)) Or (CUInt(OAM(a + 1)) << 8) Or (CUInt(OAM(a + 2)) << 16) Or (CUInt(OAM(a + 3)) << 24)
            Case &H8, &H9, &HA, &HB, &HC
                Dim a = CInt(baseAddr And &H1FFFFFF)
                If rtc.Readable AndAlso a >= &HC4 AndAlso a <= &HC8 Then
                    val = CUInt(InternalRead16(baseAddr)) Or (CUInt(InternalRead16(baseAddr + 2UI)) << 16)
                ElseIf a < ROM.Length - 3 Then
                    val = BitConverter.ToUInt32(ROM, a)
                End If
            Case &HD
                If IsEepromPort(baseAddr) Then
                    Dim bit As UInteger = EepromOutput()
                    Return bit Or (bit << 16)
                End If
                Dim a = CInt(baseAddr And &H1FFFFFF)
                If a < ROM.Length - 3 Then val = CUInt(ROM(a)) Or (CUInt(ROM(a + 1)) << 8) Or (CUInt(ROM(a + 2)) << 16) Or (CUInt(ROM(a + 3)) << 24)
            Case &HE, &HF
                val = CUInt(InternalRead8(address)) * &H1010101UI
            Case Else
                val = PrefetchBus()
        End Select

        If align <> 0 Then val = (val >> (align * 8)) Or (val << (32 - (align * 8)))
        Return val
    End Function

    Public Function Read32(address As UInteger) As UInteger
        Dim val = InternalRead32(address, consume:=True)
        OpenBus = val
        Return val
    End Function

    Private Function InternalRead16(address As UInteger, Optional consume As Boolean = False) As UShort
        ' Flash e SRAM presentano un solo byte su tutte le corsie del bus.
        If (address >> 25) = 7 Then Return CUShort(InternalRead8(address) * &H101UI)
        address = address And Not 1UI
        Select Case address >> 24
            Case &H0
                If address < BIOS.Length Then
                    If ExePC >= &H4000 Then Return CUShort(biosLatch >> CInt((address And 2UI) * 8UI))
                    Return CUShort(BIOS(address) Or (CUShort(BIOS(address + 1)) << 8))
                End If
            Case &H2 : Dim a = CInt(address And &H3FFFF) : Return CUShort(WRAM(a) Or (CUShort(WRAM(a + 1)) << 8))
            Case &H3 : Dim a = CInt(address And &H7FFF) : Return CUShort(IRAM(a) Or (CUShort(IRAM(a + 1)) << 8))

            Case &H4
                Dim ioOff = CInt(address And &HFFFF)
                If ioOff = &H800 Then Return CUShort(MemCtrl And &HFFFF)
                If ioOff = &H802 Then Return CUShort(MemCtrl >> 16)

                Dim off = CInt(address And &HFFFFFFUI)
                If off >= IO.Length Then Return OpenHalfword(address)

                Dim rawVal = CUShort(IO(off) Or (CUShort(IO(off + 1)) << 8))
                Select Case off
                    ' --- VIDEO ---
                    Case &H0 : Return rawVal ' DISPCNT
                    Case &H2 : Return rawVal And 1US ' GREENSWAP
                    Case &H4   ' DISPSTAT
                        Dim stat = rawVal And &HFF38US ' Tieni i bit RW
                        If InternalVCount >= 160 AndAlso InternalVCount < 227 Then stat = stat Or 1US
                        If CycleCount >= HBlankStart Then stat = stat Or 2US
                        If CycleCount > 0 AndAlso InternalVCount = (rawVal >> 8) Then stat = stat Or 4US
                        Return stat
                    Case &H6 : Return CUShort(InternalVCount And &HFF) ' VCOUNT
                    Case &H8, &HA : Return rawVal And &HDFFFUS ' BG0CNT, BG1CNT
                    Case &HC, &HE : Return rawVal And &HFFFFUS ' BG2CNT, BG3CNT
                    Case &H48, &H4A : Return rawVal And &H3F3FUS ' WININ, WINOUT
                    Case &H50 : Return rawVal And &H3FFFUS ' BLDCNT
                    Case &H52 : Return rawVal And &H1F1FUS ' BLDALPHA

                    ' --- AUDIO ---
                    Case &H60 : Return rawVal And &H7FUS ' SOUND1CNT_L
                    Case &H62 : Return rawVal And &HFFC0US ' SOUND1CNT_H
                    Case &H64 : Return rawVal And &H4000US ' SOUND1CNT_X (Solo bit 14 è leggibile)
                    Case &H68 : Return rawVal And &HFFC0US ' SOUND2CNT_L
                    Case &H6C : Return rawVal And &H4000US ' SOUND2CNT_X (Solo bit 14)
                    Case &H70 : Return rawVal And &HE0US ' SOUND3CNT_L
                    Case &H72 : Return rawVal And &HE000US ' SOUND3CNT_H
                    Case &H74 : Return rawVal And &H4000US ' SOUND3CNT_X (Solo bit 14)
                    Case &H78 : Return rawVal And &HFF00US ' SOUND4CNT_L
                    Case &H7C : Return rawVal And &H40FFUS ' SOUND4CNT_H
                    Case &H80 : Return rawVal And &HFF77US ' SOUNDCNT_L
                    Case &H82 : Return rawVal And &H770FUS ' SOUNDCNT_H
                    Case &H84 ' SOUNDCNT_X: i bit di stato sono di sola lettura
                        If (rawVal And &H80US) = 0 Then Return 0
                        Dim status As UShort = &H80
                        If APU IsNot Nothing Then
                            If APU.Pulse1.Enable Then status = status Or 1US
                            If APU.Pulse2.Enable Then status = status Or 2US
                            If APU.Wave.Enable Then status = status Or 4US
                            If APU.Noise.Enable Then status = status Or 8US
                        End If
                        Return status
                    Case &H88 : Return rawVal And &HC3FEUS ' SOUNDBIAS
                    Case &H66, &H6A, &H6E, &H76, &H7A, &H7E, &H86, &H8A : Return 0
                    Case &H90 To &H9F ' Wave RAM
                        If APU IsNot Nothing Then
                            Dim b0 = APU.Wave.ReadRAM(off - &H90)
                            Dim b1 = APU.Wave.ReadRAM(off - &H90 + 1)
                            Return CUShort(b0 Or (CUShort(b1) << 8))
                        Else
                            Return 0
                        End If

                    ' DMA: CNT_L non è leggibile, il bit Game Pak DRQ è solo di DMA3.
                    Case &HB8, &HC4, &HD0, &HDC : Return 0
                    Case &HBA, &HC6, &HD2 : Return rawVal And &HF7E0US
                    Case &HDE : Return rawVal And &HFFE0US

                    ' --- TIMERS ---
                    Case &H100, &H104, &H108, &H10C
                        Return TM_Counter((off - &H100) \ 4) ' Contatore Attuale
                    Case &H102, &H106, &H10A, &H10E
                        Return TM_Control((off - &H102) \ 4) And &HC7US ' TM_CNT_H (Usa solo bit 0-2, 6, 7)

                    ' --- SERIAL/KEYPAD/JOYPAD ---
                    Case &H120, &H122 : Return rawVal
                    Case &H124, &H126, &H12A
                        If off = &H12A AndAlso uart IsNot Nothing AndAlso InUartMode() Then Return ReadUartData(consume)
                        If InMultiplayer() Then Return rawVal
                        If off = &H12A AndAlso HasNormalLead() AndAlso InNormalMode() AndAlso NormalWidth() = 8 Then Return rawVal And &HFFUS
                        Return OpenHalfword(address)
                    Case &H128
                        If uart IsNot Nothing AndAlso InUartMode() Then Return ReadUartControl(consume)
                        Return ReadMultiControl()
                    Case &H130 : Return KeyState And &H3FFUS ' KEYINPUT
                    Case &H132 : Return rawVal And &HC3FFUS ' KEYCNT
                    Case &H134 : Return ReadLinkControl()
                    Case &H140 : Return rawVal And &H47US
                    Case &H150, &H152
                        If consume Then IO(&H158) = IO(&H158) And Not JoyRxPending
                        Return rawVal
                    Case &H154, &H156 : Return rawVal
                    Case &H158 : Return rawVal And JoyFlags
                    ' Metà alta non connessa di RCNT, JOYCNT e JOYSTAT: zero, non open bus.
                    Case &H136, &H142, &H15A : Return 0

                    ' --- SYSTEM ---
                    Case &H200 : Return rawVal And &H3FFFUS ' IE
                    Case &H202 : Return rawVal And &H3FFFUS ' IF
                    Case &H204 : Return WaitCnt And &H5FFFUS ' WAITCNT
                    Case &H208 : Return rawVal And &H1US ' IME
                    Case &H300 : Return rawVal And &H1US ' POSTFLG

                    Case &H206, &H20A, &H302 : Return 0
                    Case Else ' Porte non mappate o di sola scrittura
                        Return OpenHalfword(address)
                End Select

            Case &H5 : Dim a = CInt(address And &H3FF) : Return CUShort(PaletteRAM(a) Or (CUShort(PaletteRAM(a + 1)) << 8))
            Case &H6
                Dim a = VideoAddress(address)
                If a < 0 Then Return 0
                Return CUShort(VRAM(a) Or (CUShort(VRAM(a + 1)) << 8))
            Case &H7 : Dim a = CInt(address And &H3FF) : Return CUShort(OAM(a) Or (CUShort(OAM(a + 1)) << 8))
            Case &H8, &H9, &HA, &HB, &HC
                Dim a = CInt(address And &H1FFFFFF)
                If rtc.Readable AndAlso a >= &HC4 AndAlso a <= &HC8 Then Return rtc.Read(a)
                If a < ROM.Length - 1 Then Return CUShort(ROM(a) Or (CUShort(ROM(a + 1)) << 8))
            Case &HD
                If IsEepromPort(address) Then Return EepromOutput()
                Dim a = CInt(address And &H1FFFFFF)
                If a < ROM.Length - 1 Then Return CUShort(ROM(a) Or (CUShort(ROM(a + 1)) << 8))
        End Select
        Return OpenHalfword(address)
    End Function

    ' Ispezione non invasiva per i test e il debugger.
    Public Function Peek16(address As UInteger) As UShort
        Return InternalRead16(address)
    End Function

    Public Function Read16(address As UInteger) As UShort
        Dim val = InternalRead16(address, consume:=True)
        OpenBus = CUInt(val) Or (CUInt(val) << 16)
        Return val
    End Function

    Private Function InternalRead8(address As UInteger, Optional consume As Boolean = False) As Byte
        Select Case address >> 24
            Case &H0
                If address < BIOS.Length Then
                    If ExePC >= &H4000 Then Return CByte(biosLatch >> CInt((address And 3UI) * 8UI))
                    Return BIOS(CInt(address))
                End If
            Case &H2 : Return WRAM(CInt(address And &H3FFFF))
            Case &H3 : Return IRAM(CInt(address And &H7FFF))
            Case &H4
                ' Every byte of JOY_RECV is wired. In contrast the unused high
                ' UART data lane must not consume a queued byte.
                Dim joyReceive = address >= &H4000150UI AndAlso address <= &H4000153UI
                Dim readLane = (address And 1UI) = 0 OrElse joyReceive
                Return CByte(InternalRead16(address, consume AndAlso readLane) >> CInt((address And 1UI) * 8UI))
            Case &H5 : Return PaletteRAM(CInt(address And &H3FF))
            Case &H6
                Dim a = VideoAddress(address)
                If a < 0 Then Return 0
                Return VRAM(a)
            Case &H7 : Return OAM(CInt(address And &H3FF))
            Case &H8, &H9, &HA, &HB, &HC
                Dim a = CInt(address And &H1FFFFFF)
                If rtc.Readable AndAlso a >= &HC4 AndAlso a <= &HC9 Then Return CByte(rtc.Read(a And Not 1) >> ((a And 1) * 8))
                If a < ROM.Length Then Return ROM(a)
            Case &HD
                If IsEepromPort(address) Then Return If((address And 1) = 0, CByte(EepromOutput()), CByte(0))
                Dim a = CInt(address And &H1FFFFFF)
                If a < ROM.Length Then Return ROM(a)
            Case &HE, &HF
                If CartBackupType = BackupMediaType.SRAM Then Return SRAM(CInt(address And &H7FFF))
                If CartBackupType = BackupMediaType.FLASH OrElse CartBackupType = BackupMediaType.FLASH512 OrElse CartBackupType = BackupMediaType.FLASH1M Then
                    Dim a = CInt(address And &HFFFF)
                    If FlashState = 3 Then
                        If a = 0 Then Return If(CartBackupType = BackupMediaType.FLASH1M, CByte(&H62), CByte(&H32))
                        If a = 1 Then Return If(CartBackupType = BackupMediaType.FLASH1M, CByte(&H13), CByte(&H1B))
                    End If
                    Return FlashData(a + (FlashBank * &H10000))
                End If
                Return &HFF
        End Select
        Return CByte((PrefetchBus() >> ((address And 3) * 8)) And &HFF)
    End Function

    Public Function Read8(address As UInteger) As Byte
        Dim val = InternalRead8(address, consume:=True)
        OpenBus = CUInt(val) Or (CUInt(val) << 8) Or (CUInt(val) << 16) Or (CUInt(val) << 24)
        Return val
    End Function
End Class
