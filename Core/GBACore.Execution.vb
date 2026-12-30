Partial Public Class GBACore
    Private Const LineClocks As Integer = 1232
    Private Const HBlankStart As Integer = 1007
    ' I riferimenti BG vengono campionati all’inizio della linea. I passi
    ' PB/PD sono invece acquisiti verso la fine del blanking precedente.
    Private Const ReferenceLatch As Integer = 2
    Private Const AffineStepLatch As Integer = 1216
    ' La transizione LCD avvia subito l'arbitraggio DMA. La richiesta di IRQ
    ' attraversa invece il registro LCD e poi IF prima di raggiungere la CPU.
    Private Const LcdIrqDelay As Integer = 2
    Private lcdIrqMask As Integer
    Private lcdIrqAt As Long
    Private Const IrqLatency As Integer = 3
    Private Const HaltWakeClocks As Integer = 3
    Private masterClock As Long
    Private irqReady As Long = Long.MaxValue
    Private frameReady As Boolean

    Friend ReadOnly Property CyclesUntilFrame As Integer
        Get
            Dim lines = (160 - InternalVCount + 228) Mod 228
            Dim clocks = lines * LineClocks - CycleCount
            Return If(clocks > 0, clocks, clocks + 228 * LineClocks)
        End Get
    End Property

    Public ReadOnly Property TotalCycles As Long
        Get
            Return masterClock
        End Get
    End Property

    ' Il debugger avanza sempre di un solo clock in HALT. Il ciclo di un frame
    ' può invece arrivare fino al primo evento che richiede la CPU o il bus.
    Public Function StepCycle() As Boolean
        Return StepCycle(batchHalt:=False)
    End Function

    Public Function StepCycle(batchHalt As Boolean) As Boolean
        Return StepCycle(batchHalt, Integer.MaxValue)
    End Function

    ' Uno scheduler di input può interrompere il salto in HALT al clock del
    ' prossimo evento. Le istruzioni in esecuzione rimangono indivisibili.
    Public Function StepCycle(batchHalt As Boolean, haltLimit As Integer) As Boolean
        If Not IsRunning Then Return False
        frameReady = False
        If clockStopped Then
            ' Nessun fetch, clock periferico, DMA o VBlank durante il sonno.
            PollInterrupts(wasHalted:=True)
            Return frameReady
        End If

        Dim wasHalted = IsHalted
        If Not IsHalted AndAlso suspendedSwi.Kind <> BiosWait.None AndAlso R(15) = HleResumePC Then
            ResumeHleSWI()
        ElseIf Not IsHalted Then
            ExePC = R(15)
            
            If DebuggerPaused Then Return True ' Force exit frame loop
            
            If Breakpoints.Contains(ExePC) AndAlso Not IgnoreBreakpointOnce Then
                DebuggerPaused = True
                RaiseEvent BreakpointHit(Me, EventArgs.Empty)
                Return True ' Force exit frame loop
            End If
            IgnoreBreakpointOnce = False
            If ExePC >= &HF0000000UI Then
                If HLEStates.ContainsKey(ExePC) Then
                    Dim state = HLEStates(ExePC)
                    CPSR = state.ReturnCPSR
                    R(15) = state.ReturnPC
                    ThumbMode = state.ReturnThumb
                    HLEStates.Remove(ExePC)
                    Return False
                End If
            End If

            If ExePC >= &H0E010000UI OrElse (ExePC >= &H4000UI AndAlso ExePC < &H02000000UI) Then
                IsRunning = False
                Dim trace = ""
                For i = 1 To 20
                    Dim idx = (LogIndex - i + 500) Mod 500
                    trace &= $"[{i}] PC={LastPCs(idx):X8} OP={LastOpcodes(idx):X8}" & vbCrLf
                Next
                Dim regs = ""
                For i = 0 To 15 : regs &= $"R{i}={R(i):X8} " : Next
                System.Windows.Forms.MessageBox.Show($"CPU Jumped to invalid memory region at {ExePC:X8}!" & vbCrLf & trace & vbCrLf & regs)
                Return False
            End If

            ' Uscendo dal BIOS le letture protette vedono l'ultima parola in prefetch.
            If pipelineEmpty Then RefillPipeline()
            nextDataAddress = UInteger.MaxValue
            loadPending = False
            If ExePC < &H4000 Then
                ' Lo stub IRQ HLE termina a 13Ch; il latch sopravvive al ritorno.
                biosLatch = If(Not UseBIOS AndAlso ExePC = &H13CUI, &HE55EC002UI, PrefetchBus())
            End If
            If ThumbMode Then
                ExePC = ExePC And Not 1UI
                FetchCycles(ExePC + 4UI, False)
                Dim opcode = Read16(ExePC)
                LastPCs(LogIndex) = ExePC : LastOpcodes(LogIndex) = opcode : LogIndex = (LogIndex + 1) Mod 500
                UserRegs(15) = ExePC + 2UI

                ExecuteThumb(opcode)
            Else
                ExePC = ExePC And Not 3UI
                FetchCycles(ExePC + 8UI, True)
                Dim opcode = Read32(ExePC)
                LastPCs(LogIndex) = ExePC : LastOpcodes(LogIndex) = opcode : LogIndex = (LogIndex + 1) Mod 500
                UserRegs(15) = ExePC + 4UI

                If CheckCondition(opcode >> 28) Then ExecuteARM(opcode)
            End If
            If loadPending AndAlso Not clockStopped Then
                If dmaQueued <> 0 Then ServiceDMA()
                InternalCycles(1)
            End If
            If pipelineEmpty AndAlso Not clockStopped Then RefillPipeline()
        Else
            ' In HALT le periferiche restano attive, la CPU non effettua fetch.
            AdvanceHardware(If(batchHalt, Math.Min(HaltClocks(), Math.Max(1, haltLimit)), 1))
        End If

        If dmaQueued <> 0 AndAlso Not clockStopped Then ServiceDMA()
        PollInterrupts(wasHalted)
        Return frameReady
    End Function

    Private Function HaltClocks() As Integer
        ' Sul fronte di enable di un timer, con IRQ in propagazione o con una
        ' richiesta DMA in coda, conservare l'arbitraggio a singolo clock.
        If pendingTimers <> 0 OrElse lcdIrqMask <> 0 OrElse dmaQueued <> 0 OrElse PendingInterrupts() <> 0 Then Return 1

        ' AdvanceHardware spezza già l'intervallo sui latch affini. HBlank e
        ' cambio di riga possono generare DMA/IRQ e vanno osservati subito.
        Dim clocks = If(CycleCount < HBlankStart, HBlankStart, LineClocks) - CycleCount
        For i = 0 To 3
            Dim control = TM_Control(i)
            If (control And &H84) <> &H80 Then Continue For ' Disabilitato o in cascata.
            If TM_Ticks(i) < 0 Then Return 1
            Dim divisor = TimerDivisor(control And 3)
            Dim phase = CInt(masterClock And (divisor - 1))
            Dim untilOverflow = (&H10000 - CInt(TM_Counter(i))) * divisor - phase
            clocks = Math.Min(clocks, untilOverflow)
        Next
        If multiDue <> Long.MaxValue Then clocks = CInt(Math.Min(CLng(clocks), Math.Max(1L, multiDue - masterClock)))
        Return clocks
    End Function

    Private Function PendingInterrupts() As Integer
        Return (CInt(IO(&H200)) And IO(&H202)) Or ((CInt(IO(&H201)) And IO(&H203) And &H3F) << 8)
    End Function

    Private Sub RequestInterrupt(mask As Integer, atClock As Long)
        IO(&H202) = IO(&H202) Or CByte(mask And &HFF)
        IO(&H203) = IO(&H203) Or CByte(mask >> 8)
        If (IO(&H208) And 1) <> 0 AndAlso (PendingInterrupts() And mask) <> 0 Then
            irqReady = Math.Min(irqReady, atClock + IrqLatency)
        End If
    End Sub

    Private Sub QueueLcdInterrupt(mask As Integer)
        lcdIrqMask = lcdIrqMask Or mask
        lcdIrqAt = masterClock + LcdIrqDelay
    End Sub

    Private Function StopWakeMask() As Integer
        ' Tastierino e Game Pak. L'IRQ seriale è una sorgente esterna di STOP
        ' solo per SI in modalità general-purpose, non per un trasferimento seriale.
        Dim mask = &H3000
        If SiIrqArmed(ReadIO16(&H134)) Then mask = mask Or &H80
        Return mask
    End Function

    Public ReadOnly Property StopWakePending As Boolean
        Get
            Return clockStopped AndAlso (PendingInterrupts() And StopWakeMask()) <> 0
        End Get
    End Property

    Private Sub PollInterrupts(wasHalted As Boolean)
        Dim pending = PendingInterrupts()
        If clockStopped Then
            If (pending And StopWakeMask()) = 0 Then Return
            clockStopped = False
            If uart IsNot Nothing Then multiWire.RefreshUart(Me)
            ' Ripartenza digitale come HALT. Nessun tempo di parete viene
            ' addebitato ai timer; il transitorio analogico non è modellato.
        End If
        If IsHalted AndAlso pending <> 0 Then
            ' La riattivazione dipende da IE/IF anche quando IME è spento.
            ' Non eseguire istruzioni nel tempo di risveglio.
            IsHalted = False
            ' Se IF è già attivo, il ciclo di entrata conta anche per il risveglio.
            Dim resumeClocks = If(wasHalted, HaltWakeClocks, HaltWakeClocks - 1)
            ' Un HALT avvenuto mentre il DMA deteneva il bus di refill
            ' richiede di riacquisire il bus prima della nuova pipeline.
            If dmaOnBus AndAlso pipelineEmpty Then resumeClocks += 1
            AdvanceHardware(resumeClocks)
        End If
        If pending = 0 OrElse (IO(&H208) And 1) = 0 Then
            irqReady = Long.MaxValue
            Return
        End If
        If irqReady = Long.MaxValue Then irqReady = masterClock + IrqLatency
        If masterClock < irqReady OrElse (CPSR And &H80UI) <> 0 Then Return

        ' Un IRQ viene accettato soltanto al confine tra istruzioni.
        Dim oldCPSR = CPSR
        FetchCycles(R(15) + If(ThumbMode, 4UI, 8UI), Not ThumbMode)
        CPSR = (oldCPSR And Not &H3FUI) Or &H92UI
        SPSR = oldCPSR
        R(14) = R(15) + 4UI
        R(15) = &H18
        ExePC = &H18
        RefillPipeline()
    End Sub

    ' Un accesso può attraversare l'inizio di HBlank o una nuova linea.
    ' Spezzarlo mantiene timer, video e audio sulla stessa linea temporale.
    Private Sub AdvanceHardware(clocks As Integer)
        If clockStopped Then Return
        While clocks > 0
            Dim boundary As Integer
            If CycleCount < ReferenceLatch Then
                boundary = ReferenceLatch
            ElseIf CycleCount < HBlankStart Then
                boundary = HBlankStart
            ElseIf CycleCount < AffineStepLatch Then
                boundary = AffineStepLatch
            Else
                boundary = LineClocks
            End If
            Dim elapsed = Math.Min(clocks, boundary - CycleCount)
            If multiDue <> Long.MaxValue Then elapsed = CInt(Math.Min(CLng(elapsed), Math.Max(1L, multiDue - masterClock)))
            ' L'unità OBJ inizia a preparare la prossima riga al clock 40.
            ' Gli accessi CPU al registro sono esterni a questo intervallo.
            If CycleCount < 40 AndAlso CycleCount + elapsed >= 40 Then
                If InternalVCount = 227 Then
                    LatchObjInterval(0)
                ElseIf InternalVCount < 159 Then
                    LatchObjInterval(InternalVCount + 1)
                End If
            End If
            masterClock += elapsed
            CycleCount += elapsed
            clocks -= elapsed
            If APU IsNot Nothing Then APU.StepAPU(elapsed)
            TickTimers(elapsed)
            If multiDue <> Long.MaxValue AndAlso masterClock >= multiDue Then multiWire.Reached(Me)
            If lcdIrqMask <> 0 AndAlso masterClock >= lcdIrqAt Then
                ' VCOUNT è confrontato un clock dopo l’aggiornamento della linea.
                Dim blankMask = lcdIrqMask And 3
                If blankMask <> 0 Then
                    ' Il segnale LCD precede di un clock la lettura di IF.
                    RequestInterrupt(blankMask, lcdIrqAt - 1)
                    lcdIrqMask = lcdIrqMask And Not 3
                End If
                If (lcdIrqMask And 4) <> 0 AndAlso masterClock > lcdIrqAt Then
                    RequestInterrupt(4, lcdIrqAt)
                    lcdIrqMask = 0
                End If
            End If
            If CycleCount = ReferenceLatch Then
                If InternalVCount < 160 Then LatchAffineOrigins(InternalVCount)
            ElseIf CycleCount = AffineStepLatch Then
                If InternalVCount < 160 Then IncrementBGAffineRegisters()
            ElseIf CycleCount = HBlankStart Then
                IO(4) = IO(4) Or CByte(2)
                If (IO(4) And &H10) <> 0 Then QueueLcdInterrupt(2)
                If InternalVCount = 227 Then
                    LatchSprites(0)
                ElseIf InternalVCount < 159 Then
                    LatchSprites(InternalVCount + 1)
                End If
                If InternalVCount < 160 Then
                    CheckPendingDMAs(2)
                End If
            ElseIf CycleCount = LineClocks Then
                SyncWindowRaster(LineClocks)
                CycleCount = 0
                InternalVCount = (InternalVCount + 1) Mod 228
                BeginWindowLine(InternalVCount)
                IO(6) = CByte(InternalVCount)
                TickVideoCapture()
                IO(4) = IO(4) And CByte(&H38)
                If InternalVCount >= 160 AndAlso InternalVCount < 227 Then IO(4) = IO(4) Or CByte(1)
                If InternalVCount = IO(5) Then
                    IO(4) = IO(4) Or CByte(4)
                    If (IO(4) And &H20) <> 0 Then QueueLcdInterrupt(4)
                End If
                If InternalVCount = 160 Then
                    frameReady = True
                    ReloadBGAffineRegisters()
                    If (IO(4) And 8) <> 0 Then QueueLcdInterrupt(1)
                    CheckPendingDMAs(1)
                ElseIf InternalVCount < 160 Then
                    SaveLineState(InternalVCount)
                End If
                If InternalVCount >= 160 Then
                    bgHistory(0) = bgHistory(1)
                    bgHistory(1) = ReadIO16(0)
                End If
            End If
        End While
    End Sub

    Private Sub ResetCPU()
        Array.Clear(UserRegs, 0, UserRegs.Length)
        CPSR = &HD3 ' Supervisor Mode, IRQ/FIQ disabilitati
        R(15) = 0
        Array.Clear(TM_Counter, 0, 4)
        Array.Clear(TM_Reload, 0, 4)
        Array.Clear(TM_Control, 0, 4)
        Array.Clear(TM_Ticks, 0, 4)
    End Sub

    Public Sub SkipBIOS()
        CheckPairAccess()
        Array.Clear(UserRegs, 0, UserRegs.Length)
        R(0) = &H8000000
        R(1) = &HEA
        
        ' Inizializza i 3 Stack Pointers previsti dal sistema ai loro indirizzi fissi (come da doc)
        CPSR = &HD2 ' IRQ mode
        R(13) = &H3007FA0 ' SP_irq
        CPSR = &HD3 ' SVC mode
        R(13) = &H3007FE0 ' SP_svc
        CPSR = &H1F ' System Mode, IRQ abilitati come dopo il boot
        R(13) = &H3007F00 ' SP_usr

        R(15) = &H8000000
        Array.Clear(IO, 0, IO.Length)
        IO(0) = &H80
        ' RegisterRamReset prepara le matrici identità per BG2 e BG3.
        IO(&H21) = 1
        IO(&H27) = 1
        IO(&H31) = 1
        IO(&H37) = 1
        ExePC = R(15)
        biosLatch = &HE129F000UI ' Ultima parola in prefetch all’uscita del BIOS GBA
        IO(&H300) = 1 ' POSTFLG initialized to 01h by BIOS
        
        ' Inietta l'handler IRQ del BIOS per gestire correttamente il salvataggio dei registri
        ' 00000018: EA000042 (b 128h)
        BIOS(&H18) = &H42 : BIOS(&H19) = &H0 : BIOS(&H1A) = &H0 : BIOS(&H1B) = &HEA
        ' 00000128: E92D500F (stmfd r13!,r0-r3,r12,r14)
        BIOS(&H128) = &HF : BIOS(&H129) = &H50 : BIOS(&H12A) = &H2D : BIOS(&H12B) = &HE9
        ' 0000012C: E3A00404 (mov r0,4000000h)
        BIOS(&H12C) = &H4 : BIOS(&H12D) = &H4 : BIOS(&H12E) = &HA0 : BIOS(&H12F) = &HE3
        ' 00000130: E28FE000 (add r14,r15,0h)
        BIOS(&H130) = &H0 : BIOS(&H131) = &HE0 : BIOS(&H132) = &H8F : BIOS(&H133) = &HE2
        ' 00000134: E510F004 (ldr r15,[r0,-4h])
        BIOS(&H134) = &H4 : BIOS(&H135) = &HF0 : BIOS(&H136) = &H10 : BIOS(&H137) = &HE5
        ' 00000138: E8BD500F (ldmfd r13!,r0-r3,r12,r14)
        BIOS(&H138) = &HF : BIOS(&H139) = &H50 : BIOS(&H13A) = &HBD : BIOS(&H13B) = &HE8
        ' 0000013C: E25EF004 (subs r15,r14,4h)
        BIOS(&H13C) = &H4 : BIOS(&H13D) = &HF0 : BIOS(&H13E) = &H5E : BIOS(&H13F) = &HE2
    End Sub
End Class
