Partial Public Class GBACore
    ' GBATEK: ARM CPU Instruction Cycle Times, WAITCNT e GamePak Prefetch.
    ' Ogni voce include il clock del trasferimento oltre ai waitstate.
    Private Shared ReadOnly FirstAccess As Integer() = {5, 4, 3, 9}
    Private Const PrefetchHalfwords As Integer = 8
    Private pipelineEmpty As Boolean = True
    Private fetchSequential As Boolean
    Private prefetchClocks As Integer
    Private nextDataAddress As UInteger
    Private loadPending As Boolean

    Private Function RomSequentialClocks(bank As Integer) As Integer
        If (WaitCnt And (1 << (4 + 3 * bank))) <> 0 Then Return 2
        Return 1 + (2 << bank)
    End Function

    ' Conflitti sulla metà BG della VRAM. Un accesso a 32 bit occupa due
    ' slot a 16 bit. Il banco OBJ è indipendente da questi fetch di sfondo.
    ' Sequenze: https://nba-emu.github.io/hw-docs/ppu/background.html
    Private Function VideoClocks(address As UInteger, word As Boolean) As Integer
        Dim beats = If(word, 2, 1)
        If InternalVCount >= 160 OrElse CycleCount >= 1006 Then Return beats
        Dim display = ReadIO16(0)
        ' Il fetch usa l’abilitazione latched sulla linea e quella corrente;
        ' il ritardo di visualizzazione del compositore è un vincolo distinto.
        Dim active = display And bgHistory(1) And &HF00US
        If active = 0 OrElse (display And &H80) <> 0 Then Return beats
        Dim mode = display And 7
        Dim offset = CInt(address And &H1FFFFUI)
        If offset >= If(mode >= 3, &H14000, &H10000) Then Return beats

        Dim elapsed = 0
        For beat = 1 To beats
            While BackgroundFetch(CycleCount + elapsed, mode, active)
                elapsed += 1
            End While
            elapsed += 1
        Next
        Return elapsed
    End Function

    Private Function BackgroundFetch(dot As Integer, mode As Integer, active As Integer) As Boolean
        If dot > 1005 Then Return False
        Dim phase = (dot - 31) And 3
        Select Case mode
            Case 3 To 5
                Return (active And &H400) <> 0 AndAlso dot >= 31 AndAlso phase = 3
            Case 2
                Return dot >= 31 AndAlso (active And If(phase < 2, &H800, &H400)) <> 0
            Case 1
                If phase >= 2 Then Return dot >= 31 AndAlso (active And &H400) <> 0
            Case 0
                ' Quattro sfondi di testo, uno per ogni fase.
            Case Else
                Return False
        End Select
        If (active And (1 << (8 + phase))) = 0 Then Return False
        Dim slot = dot - 31 - phase + 4 * (IO(&H10 + phase * 4) And 7)
        If slot < 0 Then Return False
        Select Case slot And 31
            Case 0, 4, 20 : Return True
            Case 12, 28 : Return (IO(8 + phase * 2) And &H80) <> 0
            Case Else : Return False
        End Select
    End Function

    Private Function BusClocks(address As UInteger, word As Boolean, sequential As Boolean) As Integer
        Select Case address >> 24
            Case 2 ' EWRAM: bus a 16 bit, MEMCNT 24..27
                Dim half = 16 - CInt((MemCtrl >> 24) And 15UI)
                Return If(word, 2 * half, half)
            Case 5 ' Palette
                Return If(word, 2, 1)
            Case 6 ' VRAM
                Return VideoClocks(address, word)
            Case 8 To 13 ' Game Pak: il secondo halfword è sempre sequenziale
                Dim bank = CInt(address >> 25) - 4
                Dim second = RomSequentialClocks(bank)
                Dim first = second
                If Not sequential OrElse (address And &H1FFFFUI) = 0 Then
                    first = FirstAccess((WaitCnt >> (2 + 3 * bank)) And 3)
                End If
                Return first + If(word, second, 0)
            Case 14, 15 ' SRAM: una sola transazione a 8 bit
                Return FirstAccess(WaitCnt And 3)
            Case Else ' BIOS, IWRAM, I/O, OAM
                Return 1
        End Select
    End Function

    Private Sub BreakFetchSequence()
        prefetchClocks = 0
        fetchSequential = False
    End Sub

    ' Il credito comprende anche l'halfword in corso. Un hit occupa comunque
    ' un clock CPU, durante il quale il bus può iniziare il prossimo prefetch.
    Private Sub FreeGamePakBus(clocks As Integer)
        If (WaitCnt And &H4000US) = 0 Then
            BreakFetchSequence()
        ElseIf fetchSequential AndAlso ExePC >= &H8000000UI AndAlso ExePC < &HE000000UI Then
            Dim bank = CInt(ExePC >> 25) - 4
            prefetchClocks = Math.Min(prefetchClocks + clocks, PrefetchHalfwords * RomSequentialClocks(bank))
        End If
    End Sub

    ' L'ultimo ciclo di un prefetch Game Pak non può essere interrotto.
    Private Function PrefetchCollision(extraClocks As Integer) As Integer
        If (WaitCnt And &H4000US) = 0 OrElse Not fetchSequential OrElse
            ExePC < &H8000000UI OrElse ExePC >= &HE000000UI Then Return 0
        Dim half = RomSequentialClocks(CInt(ExePC >> 25) - 4)
        Dim progress = prefetchClocks + extraClocks
        If progress >= half * PrefetchHalfwords Then Return 0
        Return If(progress Mod half = half - 1, 1, 0)
    End Function

    Private Sub FetchCycles(address As UInteger, word As Boolean)
        If dmaQueued <> 0 Then ServiceDMA()
        dmaOnBus = False
        Dim clocks = BusClocks(address, word, fetchSequential)
        If prefetchClocks > 0 Then
            If (address And &H1FFFFUI) = 0 OrElse address < &H8000000UI OrElse address >= &HE000000UI Then
                prefetchClocks = 0
            Else
                Dim overlap = Math.Min(prefetchClocks, clocks - 1)
                prefetchClocks -= overlap
                clocks -= overlap
            End If
        End If
        fetchSequential = True
        AdvanceHardware(clocks)
    End Sub

    ' La terza lettura della pipeline coincide con l'esecuzione dell'istruzione.
    Private Sub RefillPipeline()
        ' Il DMA può fermare la CPU quando la pipeline è ancora vuota.
        If dmaQueued <> 0 Then ServiceDMA()
        If IsHalted Then Return
        Dim word = Not ThumbMode
        Dim target = R(15) And If(word, Not 3UI, Not 1UI)
        BreakFetchSequence()
        FetchCycles(target, word)
        FetchCycles(target + If(word, 4UI, 2UI), word)
        pipelineEmpty = False
    End Sub

    Private Sub InternalCycles(clocks As Integer)
        FreeGamePakBus(clocks)
        AdvanceHardware(clocks)
    End Sub

    ' MUL e SMULL terminano anche davanti a byte di estensione del segno.
    ' UMULL termina prima soltanto per byte alti tutti a zero.
    Private Shared Function MultiplyIterations(multiplier As UInteger, Optional unsignedLong As Boolean = False) As Integer
        If Not unsignedLong AndAlso (multiplier And &H80000000UI) <> 0 Then multiplier = Not multiplier
        If multiplier < &H100UI Then Return 1
        If multiplier < &H10000UI Then Return 2
        If multiplier < &H1000000UI Then Return 3
        Return 4
    End Function

    ' Solo le istruzioni CPU passano da qui: debugger, DMA e letture interne
    ' delle periferiche non devono fatturare una seconda volta il trasferimento.
    Private Function BeginCpuAccess(address As UInteger, word As Boolean, load As Boolean) As Integer
        If dmaQueued <> 0 Then ServiceDMA()
        Dim sequential = (address = nextDataAddress)
        Dim clocks = BusClocks(address, word, sequential)
        nextDataAddress = address + 4UI
        If load Then loadPending = True
        If address >= &H8000000UI AndAlso address < &H10000000UI Then
            clocks += PrefetchCollision(0)
            BreakFetchSequence()
        Else
            FreeGamePakBus(clocks)
        End If
        Return clocks
    End Function

    Private Sub CpuAccess(address As UInteger, word As Boolean, load As Boolean)
        AdvanceHardware(BeginCpuAccess(address, word, load))
        ' Una lettura su spazio non decodificato non riserva la fase dati.
        ' Se il DMA acquisisce il bus in quel clock, ne vediamo il latch.
        If dmaQueued <> 0 AndAlso load AndAlso address >= &H10000000UI Then ServiceDMA()
    End Sub

    Private Function CpuRead8(address As UInteger) As Byte
        CpuAccess(address, False, True)
        Return Read8(address)
    End Function

    Private Function CpuRead16(address As UInteger) As UShort
        CpuAccess(address, False, True)
        Return Read16(address)
    End Function

    Private Function CpuRead32(address As UInteger) As UInteger
        CpuAccess(address, True, True)
        Return Read32(address)
    End Function

    Private Sub CpuWrite8(address As UInteger, value As Byte)
        CpuAccess(address, False, False)
        Write8(address, value)
    End Sub

    Private Sub CpuWrite16(address As UInteger, value As UShort)
        CpuAccess(address, False, False)
        Write16(address, value)
    End Sub

    Private Sub CpuWrite32(address As UInteger, value As UInteger)
        TimedWordStore(address, value, BeginCpuAccess(address, True, False))
    End Sub
End Class
