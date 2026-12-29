Partial Public Class GBACore
    Private Sub HandleSWI(id As Integer)
        If id >= &H2B Then
            Return ' Real GBA BIOS does nothing for unknown SWIs
        End If

        If UseBIOS Then
            Dim retAddr = ExePC + If(ThumbMode, 2UI, 4UI)

            Dim oldCPSR = CPSR
            CPSR = (CPSR And Not &H1FUI) Or &H13UI ' SVC mode
            CPSR = CPSR Or &H80UI ' Disable IRQ
            SPSR = oldCPSR
            R(14) = retAddr
            ThumbMode = False
            R(15) = &H8
            ExePC = &H8
            Return
        End If

        If id >= &H2A Then
            Dim customHandler = Read32(&H3007FFC)
            If customHandler <> 0 Then
                Dim retAddr = ExePC + If(ThumbMode, 2UI, 4UI)
                Dim magicAddr = &HF0000000UI Or HLECounter
                HLECounter += 1

                HLEStates(magicAddr) = New HLEState With {
                    .ReturnCPSR = CPSR,
                    .ReturnPC = retAddr,
                    .ReturnThumb = ThumbMode
                }

                CPSR = (CPSR And Not &H1FUI) Or &H1FUI ' System mode
                R(14) = magicAddr
                R(11) = CUInt(id)

                If (customHandler And 1) <> 0 Then
                    ThumbMode = True
                    R(15) = customHandler And Not 1UI
                Else
                    ThumbMode = False
                    R(15) = customHandler And Not 3UI
                End If
                ExePC = R(15)
            End If
            Return
        End If

        Dim returnPC = R(15)
        ' Il dispatcher legge il numero del servizio nella memoria del chiamante.
        Dim serviceByte = ExePC + If(ThumbMode, 0UI, 2UI)
        BreakFetchSequence()
        ExePC = &H8UI
        AdvanceHardware(BusClocks(serviceByte, False, False))

        Select Case id
            Case &H0 ' SoftReset
                Dim bootRam = IRAM(&H7FFA) <> 0
                Array.Clear(IRAM, &H7E00, &H200)
                Array.Clear(UserRegs)
                CPSR = &H1FUI
                IRQRegs(0) = &H3007FA0UI
                SVCRegs(0) = &H3007FE0UI
                R(13) = &H3007F00UI
                R(15) = If(bootRam, &H2000000UI, &H8000000UI)
                Return

            Case &H1 ' RegisterRamReset
                Dim flags = R(0) And &HFF
                If (flags And 1) <> 0 Then Array.Clear(WRAM, 0, WRAM.Length)
                If (flags And 2) <> 0 Then Array.Clear(IRAM, 0, &H7E00) ' Lascia intatti gli ultimi 512 byte (Stack)
                If (flags And 4) <> 0 Then Array.Clear(PaletteRAM, 0, PaletteRAM.Length)
                If (flags And 8) <> 0 Then Array.Clear(VRAM, 0, VRAM.Length)
                If (flags And 16) <> 0 Then
                    Array.Clear(OAM, 0, OAM.Length)
                    oamDirty = True
                End If
                ' Nota: flag per SIO, Sound e OtherRegs per ora ignorati.

            Case &H2 ' Halt
                AdvanceHardware(35)
                SuspendHleSWI(BiosWait.Halt)
                Return
            Case &H4, &H5 ' IntrWait / VBlankIntrWait
                BiosIntrWait(id = &H5)
                Return
            Case &H6, &H7 ' Div / DivArm
                BiosDiv(id = &H7)
            Case &H8
                BiosSqrt()
            Case &H9
                Dim clocks As Integer = 0
                R(0) = CUInt(FixedAtan(CInt(R(0)), clocks))
                AdvanceHardware(clocks)
            Case &HA
                BiosAtan2()
            Case &HB, &HC
                BiosCpuSet(id = &HC)
                If IsHalted Then Return

            Case &HF ' ObjAffineSet - compute affine parameters from scale/angle
                Dim count = CInt(R(2))
                Dim stride = CInt(R(3))
                Dim srcA = R(0)
                Dim dstA = R(1)
                For idx = 0 To count - 1
                    Dim sx = CShort(Read16(srcA))
                    Dim sy = CShort(Read16(srcA + 2UI))
                    Dim theta = CUShort(Read16(srcA + 4UI))
                    Dim a = theta / 65536.0 * 2.0 * Math.PI
                    Dim cosA = CShort(Math.Round(Math.Cos(a) * 256.0))
                    Dim sinA = CShort(Math.Round(Math.Sin(a) * 256.0))
                    ' pa = sx * cos, pb = -sx * sin, pc = sy * sin, pd = sy * cos
                    Write16(dstA, CUShort(CShort(sx * cosA / 256)))
                    Write16(dstA + CUInt(stride), CUShort(CShort(-sx * sinA / 256)))
                    Write16(dstA + CUInt(stride * 2), CUShort(CShort(sy * sinA / 256)))
                    Write16(dstA + CUInt(stride * 3), CUShort(CShort(sy * cosA / 256)))
                    srcA += 8UI : dstA += CUInt(stride * 4)
                Next

            Case &H10
                BiosBitUnpack()
            Case &H11, &H12
                BiosLz77(id = &H12)
            Case &H13
                BiosHuffman()
            Case &H14, &H15
                BiosRunLength(id = &H15)
            Case &H16, &H17, &H18
                BiosDiffFilter(id)

            Case &H1D ' SoundDriverVSync
                ' An extremely short system call that resets the sound DMA.
                ' The timing is extremely critical, so call this function immediately after the V-Blank.
                ' We need to stop and restart the Sound DMAs (1 and 2).
                If APU IsNot Nothing Then
                    For ch = 1 To 2
                        Dim ctrlOff = &HBA + (ch * 12)
                        Dim ctrl = CUShort(IO(ctrlOff) Or (CUShort(IO(ctrlOff + 1)) << 8))
                        If (ctrl And &H8000) <> 0 AndAlso ((ctrl >> 12) And 3) = 3 Then
                            ' Reload DMASrc, DMADst, DMACurrentCount
                            Dim base = CUInt(&HB0 + (ch * 12))
                            DMASrc(ch) = Read32(&H4000000UI + base)
                            DMADst(ch) = Read32(&H4000000UI + base + 4)
                            Dim cnt As Integer = Read16(&H4000000UI + base + 8)
                            If ch < 3 Then cnt = cnt And &H3FFF Else cnt = cnt And &HFFFF
                            If cnt = 0 Then cnt = If(ch = 3, &H10000, &H4000)
                            DMACurrentCount(ch) = cnt
                        End If
                    Next
                End If

            Case &H28 ' SoundDriverVSyncOff
                ' Stop sound DMA
                If APU IsNot Nothing Then
                    For ch = 1 To 2
                        Dim ctrlOff = &HBA + (ch * 12)
                        Dim ctrl = CUShort(IO(ctrlOff) Or (CUShort(IO(ctrlOff + 1)) << 8))
                        If (ctrl And &H8000) <> 0 AndAlso ((ctrl >> 12) And 3) = 3 Then
                            Dim clr = CUShort(ctrl And &H7FFF)
                            IO(ctrlOff) = CByte(clr And &HFF)
                            IO(ctrlOff + 1) = CByte((clr >> 8) And &HFF)
                        End If
                    Next
                End If

            Case &H29 ' SoundDriverVSyncOn
                ' Restart sound DMA
                If APU IsNot Nothing Then
                    For ch = 1 To 2
                        Dim ctrlOff = &HBA + (ch * 12)
                        Dim ctrl = CUShort(IO(ctrlOff) Or (CUShort(IO(ctrlOff + 1)) << 8))
                        If (ctrl And &H8000) = 0 AndAlso ((ctrl >> 12) And 3) = 3 Then
                            Dim set_en = CUShort(ctrl Or &H8000)
                            IO(ctrlOff) = CByte(set_en And &HFF)
                            IO(ctrlOff + 1) = CByte((set_en >> 8) And &HFF)
                            ' Reload logic
                            Dim base = CUInt(&HB0 + (ch * 12))
                            DMASrc(ch) = Read32(&H4000000UI + base)
                            DMADst(ch) = Read32(&H4000000UI + base + 4)
                            Dim cnt As Integer = Read16(&H4000000UI + base + 8)
                            If ch < 3 Then cnt = cnt And &H3FFF Else cnt = cnt And &HFFFF
                            If cnt = 0 Then cnt = If(ch = 3, &H10000, &H4000)
                            DMACurrentCount(ch) = cnt
                        End If
                    Next
                End If
        End Select
        FinishHleSWI(returnPC)
    End Sub

    Private Sub FinishHleSWI(returnPC As UInteger)
        biosLatch = &HE3A02004UI ' Prefetch protetto dopo il rientro dalla SWI
        R(15) = returnPC
        ExePC = returnPC
    End Sub

    ' Una SWI bloccante non esegue di nuovo l'istruzione chiamante. L'IRQ può
    ' entrare e tornare normalmente, poi si completa il servizio sospeso.
    Private Const HleResumePC As UInteger = &H8UI
    Private Enum BiosWait As Byte
        None
        Halt
        IntrWait
        Copy
        CopyDma
    End Enum

    Private Structure HleContinuation
        Public ReturnPC As UInteger
        Public ReturnStatus As UInteger
        Public Kind As BiosWait
        Public Mask As UShort
    End Structure
    Private suspendedSwi As HleContinuation

    Private Sub SuspendHleSWI(kind As BiosWait, Optional mask As UShort = 0)
        suspendedSwi = New HleContinuation With {
            .ReturnPC = R(15), .ReturnStatus = CPSR, .Kind = kind, .Mask = mask
        }
        CPSR = (CPSR And Not &H3FUI) Or &H1FUI
        R(15) = HleResumePC
        IsHalted = True
    End Sub

    Private Function TakeBiosFlags(mask As UShort) As UShort
        ' IE/IF appartengono all'hardware. La ISR del gioco registra invece
        ' gli eventi in IWRAM: consumare solo quelli richiesti dal chiamante.
        Dim flags = Read16(&H3007FF8UI)
        Dim matched As UShort = flags And mask
        If matched <> 0 Then Write16(&H3007FF8UI, flags And Not matched)
        Return matched
    End Function

    Private Sub BiosIntrWait(vblank As Boolean)
        If vblank Then
            R(0) = 1UI
            R(1) = 1UI
        End If
        Dim mask = CUShort(R(1))
        Dim discard = R(0) <> 0
        Dim matched = TakeBiosFlags(mask)
        Write16(&H4000208UI, 1US)
        If Not discard AndAlso matched <> 0 Then
            R(0) = matched
            R(3) = 0UI
            AdvanceHardware(79)
            FinishHleSWI(R(15))
            Return
        End If
        AdvanceHardware(If(vblank, 55, If(discard, 53, 59)))
        SuspendHleSWI(BiosWait.IntrWait, mask)
    End Sub

    Private Sub ResumeHleSWI()
        ExePC = HleResumePC
        If suspendedSwi.Kind = BiosWait.IntrWait Then
            Dim matched = TakeBiosFlags(suspendedSwi.Mask)
            Write16(&H4000208UI, 1US)
            If matched = 0 Then
                ' Un IRQ non richiesto può risvegliare HALT, ma non IntrWait.
                AdvanceHardware(19)
                IsHalted = True
                Return
            End If
            R(0) = matched
            R(3) = 0UI
            AdvanceHardware(42)
        ElseIf suspendedSwi.Kind = BiosWait.Halt Then
            AdvanceHardware(19)
        ElseIf suspendedSwi.Kind = BiosWait.CopyDma Then
            ' L'interruzione ha già ricaricato la pipeline al ritorno dalla ISR.
            AdvanceHardware(If(pipelineEmpty, CopyEpilogue - 2, CopyEpilogue - 4))
        Else
            AdvanceHardware(CopyEpilogue)
        End If
        CPSR = suspendedSwi.ReturnStatus
        FinishHleSWI(suspendedSwi.ReturnPC)
        suspendedSwi = Nothing
        RefillPipeline()
    End Sub
End Class
