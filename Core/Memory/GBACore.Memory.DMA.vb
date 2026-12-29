Partial Public Class GBACore
    Private DMALatch(3) As UInteger
    Private dmaReadyAt(3) As Long
    Private dmaQueued As Integer
    Private dmaActive As Integer
    Private dmaOnBus As Boolean
    Private captureRunning As Boolean

    ' Due cicli di avvio non occupano il bus. L'arbitraggio avviene al successivo
    ' accesso CPU o prima della coppia lettura/scrittura di un DMA meno prioritario.
    Private Sub QueueDMA(ch As Integer, Optional requestDelay As Integer = 0)
        Dim mask = 1 << ch
        If ((dmaQueued Or dmaActive) And mask) <> 0 Then Return
        dmaReadyAt(ch) = masterClock + 2 + requestDelay
        dmaQueued = dmaQueued Or mask
    End Sub

    Private Shared Function UsesExternalBus(address As UInteger) As Boolean
        Dim region = (address >> 24) And 15UI
        Return region = 2 OrElse region >= 8
    End Function

    Private Sub ServiceDMA(Optional limit As Integer = 4)
        For ch As Integer = 0 To limit - 1
            Dim mask = 1 << ch
            If (dmaQueued And mask) = 0 OrElse masterClock < dmaReadyAt(ch) Then Continue For
            dmaQueued = dmaQueued And Not mask
            Dim ctrlOff = &HBA + ch * 12
            Dim ctrl = CUShort(IO(ctrlOff) Or (CUShort(IO(ctrlOff + 1)) << 8))
            If (ctrl And &H8000US) = 0 Then Continue For
            dmaActive = dmaActive Or mask
            AdvanceHardware(1) ' Acquisizione del bus
            Dim externalTransfer = UsesExternalBus(DMASrc(ch)) OrElse UsesExternalBus(DMADst(ch))
            RunDMA(ch, ctrl)
            AdvanceHardware(1) ' Rilascio del bus
            ' Una transazione esterna interrompe la sequenzialità dei fetch
            ' CPU quando la coda di prefetch non è attiva.
            If externalTransfer AndAlso (WaitCnt And &H4000US) = 0 Then BreakFetchSequence()
            dmaActive = dmaActive And Not mask
            dmaOnBus = True
        Next
    End Sub

    ' Il contatore della cartuccia avanza di una halfword per strobo, anche
    ' in scrittura. Gli indirizzi logici di DMA restano invece indipendenti.
    ' Un cambio di pagina di 128 KiB impone un nuovo ciclo non sequenziale.
    Private Shared Function MapDmaRom(address As UInteger, stepSize As UInteger,
                                      ByRef nextRom As UInteger, ByRef sequential As Boolean) As UInteger
        If address < &H8000000UI OrElse address >= &HE000000UI Then Return address
        ' Il bus toglie /CS dopo l’ultima halfword logica della pagina:
        ' con SRC_DEC non coincide con il cambio di pagina dell’indirizzo successivo.
        sequential = nextRom <> 0 AndAlso (address Xor nextRom) < &H2000000UI
        Dim current = If(sequential, (address And Not &H1FFFFUI) Or (nextRom And &H1FFFFUI), address)
        nextRom = If(((address + stepSize) And &H1FFFFUI) = 0, 0UI, current + stepSize)
        Return current
    End Function

    ' Il dato sorgente viene campionato prima del trasferimento di scrittura.
    Private Function BeginDmaTransfer(ch As Integer, src As UInteger, dst As UInteger,
                                      word As Boolean, first As Boolean,
                                      srcSeq As Boolean, dstSeq As Boolean) As Integer
        If (dmaQueued And ((1 << ch) - 1)) <> 0 Then ServiceDMA(ch)
        Dim srcGamePak = src >= &H8000000UI AndAlso src < &HE000000UI
        Dim dstGamePak = dst >= &H8000000UI AndAlso dst < &HE000000UI
        Dim readClocks = BusClocks(src, word, srcSeq)
        If first AndAlso (srcGamePak OrElse dstGamePak) Then
            Dim beforeRom = If(srcGamePak, 1, 1 + readClocks)
            readClocks += PrefetchCollision(beforeRom)
        End If
        AdvanceHardware(readClocks)
        Return BusClocks(dst, word, dstSeq)
    End Function

    Private Function DmaCount(ch As Integer) As Integer
        Dim offset = &HB8 + ch * 12
        Dim count = CInt(IO(offset)) Or (CInt(IO(offset + 1)) << 8)
        If ch < 3 Then count = count And &H3FFF
        If count <> 0 Then Return count
        Return If(ch = 3, &H10000, &H4000)
    End Function

    Private Sub CheckDMA(offset As Integer, value As UShort, oldVal As UShort)
        Dim ch = -1
        Select Case offset
            Case &HBA : ch = 0
            Case &HC6 : ch = 1
            Case &HD2 : ch = 2
            Case &HDE : ch = 3
        End Select
        If ch <> -1 Then
            Dim wasEnabled = (oldVal And &H8000) <> 0
            Dim nowEnabled = (value And &H8000) <> 0
            If Not nowEnabled Then
                dmaQueued = dmaQueued And Not (1 << ch)
                If ch = 3 Then captureRunning = False
            End If
            If nowEnabled AndAlso Not wasEnabled Then
                If ch = 3 Then captureRunning = False
                Dim base = CInt(&HB0 + (ch * 12))

                ' Leggiamo direttamente dall'array IO, NON usare Read32/Read16
                ' perché per la CPU questi registri sono Write-Only e ritornerebbero 0!
                DMASrc(ch) = CUInt(IO(base)) Or (CUInt(IO(base + 1)) << 8) Or (CUInt(IO(base + 2)) << 16) Or (CUInt(IO(base + 3)) << 24)
                DMADst(ch) = CUInt(IO(base + 4)) Or (CUInt(IO(base + 5)) << 8) Or (CUInt(IO(base + 6)) << 16) Or (CUInt(IO(base + 7)) << 24)

                DMACurrentCount(ch) = DmaCount(ch)

                Dim startTiming = (value >> 12) And 3
                If startTiming = 0 Then QueueDMA(ch)
            End If
        End If
    End Sub

    Private Sub RunDMA(ch As Integer, ctrl As UShort)
        Dim base = CInt(&HB0 + (ch * 12))
        Dim src = DMASrc(ch)
        Dim dst = DMADst(ch)

        ' Solo DMA3 può scrivere sul Game Pak e DMA0 non può leggerlo.
        src = src And If(ch = 0, &H7FFFFFFUI, &HFFFFFFFUI)
        dst = dst And If(ch = 3, &HFFFFFFFUI, &H7FFFFFFUI)

        Dim isSoundDMA = (ch = 1 OrElse ch = 2) AndAlso ((ctrl >> 12) And 3) = 3
        Dim transferCount = If(isSoundDMA, 4, DMACurrentCount(ch))

        If ch = 3 AndAlso CartBackupType = BackupMediaType.EEPROM Then
            If (dst >> 24) = &HD Then
                ' DMA to EEPROM (Command)
                Dim addrBits = If(transferCount <= 10 OrElse (transferCount > 17 AndAlso transferCount <= 74), 6, 14)
                Dim stream(transferCount - 1) As Byte
                Dim s = src
                For i As Integer = 0 To transferCount - 1
                    Dim writeClocks = BeginDmaTransfer(ch, s, dst, False, i = 0, i <> 0, i <> 0)
                    stream(i) = CByte(Read16(s) And 1)
                    AdvanceHardware(writeClocks)
                    s += 2
                Next
                If transferCount >= 2 AndAlso stream(0) = 1 AndAlso stream(1) = 1 Then
                    ' Read Request
                    Dim addr = 0
                    For i As Integer = 0 To addrBits - 1
                        addr = (addr << 1) Or stream(2 + i)
                    Next
                    EEPROMAddress = addr * 8
                ElseIf transferCount >= 2 AndAlso stream(0) = 1 AndAlso stream(1) = 0 Then
                    ' Write Request
                    Dim addr = 0
                    For i As Integer = 0 To addrBits - 1
                        addr = (addr << 1) Or stream(2 + i)
                    Next
                    Dim data(7) As Byte
                    For b As Integer = 0 To 7
                        Dim bval = 0
                        For i As Integer = 0 To 7
                            bval = (bval << 1) Or stream(2 + addrBits + (b * 8) + i)
                        Next
                        data(b) = CByte(bval And &HFF)
                    Next
                    Array.Copy(data, 0, EEPROMData, addr * 8, 8)
                    BatteryModified = True
                End If
                Dim clr2 = CUShort(ctrl And &H7FFF)
                IO(base + 10) = CByte(clr2 And &HFF) : IO(base + 11) = CByte((clr2 >> 8) And &HFF)
                If (ctrl And &H4000) <> 0 Then
                    RequestInterrupt(1 << (8 + ch), masterClock)
                End If
                Return
            ElseIf (src >> 24) = &HD Then
                ' DMA from EEPROM (Read Data)
                Dim stream(67) As Byte
                For i As Integer = 0 To 3 : stream(i) = 0 : Next
                For b As Integer = 0 To 7
                    Dim bval = EEPROMData(EEPROMAddress + b)
                    For i As Integer = 0 To 7
                        stream(4 + (b * 8) + i) = CByte((bval >> (7 - i)) And 1)
                    Next
                Next
                Dim d = dst
                For i As Integer = 0 To transferCount - 1
                    Dim writeClocks = BeginDmaTransfer(ch, src, d, False, i = 0, i <> 0, i <> 0)
                    AdvanceHardware(writeClocks)
                    Write16(d, If(i < 68, stream(i), CByte(0)))
                    d += 2
                Next
                Dim clr2 = CUShort(ctrl And &H7FFF)
                IO(base + 10) = CByte(clr2 And &HFF) : IO(base + 11) = CByte((clr2 >> 8) And &HFF)
                If (ctrl And &H4000) <> 0 Then
                    RequestInterrupt(1 << (8 + ch), masterClock)
                End If
                Return
            End If
        End If

        Dim is32 = (ctrl And &H400) <> 0
        Dim dstM = (ctrl And &H60) >> 5
        Dim srcM = (ctrl And &H180) >> 7

        If isSoundDMA Then
            dstM = 2
            is32 = True
        End If

        Dim nextRom As UInteger = 0
        Dim stepSz = If(is32, 4UI, 2UI)
        ' A differenza di LDR, il DMA allinea gli indirizzi senza ruotare il dato.
        src = src And Not (stepSz - 1UI)
        dst = dst And Not (stepSz - 1UI)
        For i As Integer = 0 To transferCount - 1
            Dim srcSeq = i > 0, dstSeq = i > 0
            Dim readAddr = MapDmaRom(src, stepSz, nextRom, srcSeq)
            Dim writeAddr = MapDmaRom(dst, stepSz, nextRom, dstSeq)
            Dim writeClocks = BeginDmaTransfer(ch, readAddr, writeAddr, is32, i = 0, srcSeq, dstSeq)
            ' Una sorgente BIOS o non mappata conserva il dato precedente dello stesso canale.
            If src >= &H2000000UI Then
                If is32 Then
                    DMALatch(ch) = Read32(readAddr)
                Else
                    Dim half As UInteger = Read16(readAddr)
                    DMALatch(ch) = half Or (half << 16)
                End If
            End If
            AdvanceHardware(writeClocks)
            If is32 Then
                Write32(writeAddr, DMALatch(ch))
            Else
                Write16(writeAddr, CUShort(DMALatch(ch) >> CInt((dst And 2UI) * 8UI)))
            End If
            Select Case srcM
                Case 0 : src += stepSz
                Case 1 : src -= stepSz
                Case 3 : src += stepSz
            End Select
            Select Case dstM
                Case 0, 3 : dst += stepSz
                Case 1 : dst -= stepSz
            End Select
        Next

        DMASrc(ch) = src
        DMADst(ch) = dst

        DMACurrentCount(ch) -= transferCount
        Dim finished = (DMACurrentCount(ch) <= 0)

        If finished Then
            Dim repeat = (ctrl And &H200) <> 0
            If repeat AndAlso ((ctrl >> 12) And 3) <> 0 Then
                ' Lettura diretta da array IO per il reload
                DMACurrentCount(ch) = DmaCount(ch)

                If dstM = 3 Then
                    DMADst(ch) = CUInt(IO(base + 4)) Or (CUInt(IO(base + 5)) << 8) Or (CUInt(IO(base + 6)) << 16) Or (CUInt(IO(base + 7)) << 24)
                End If
            Else
                Dim clr = CUShort(ctrl And &H7FFF)
                IO(base + 10) = CByte(clr And &HFF) : IO(base + 11) = CByte((clr >> 8) And &HFF)
            End If

            If (ctrl And &H4000) <> 0 Then
                RequestInterrupt(1 << (8 + ch), masterClock)
            End If
        End If
    End Sub

    ' DMA3 Special: il primo fronte utile è a VCOUNT 2. Un canale armato
    ' più tardi deve attendere il frame successivo, non la prossima linea.
    Private Sub TickVideoCapture()
        If (IO(&HDF) And &HB0) <> &HB0 Then
            captureRunning = False
            Return
        End If
        If InternalVCount = 2 Then captureRunning = True
        If Not captureRunning Then Return
        If InternalVCount = 162 Then
            IO(&HDF) = IO(&HDF) And &H7F
            captureRunning = False
            Return
        End If
        ' La richiesta di cattura è tre clock più tardi rispetto al fronte VCOUNT.
        QueueDMA(3, requestDelay:=3)
    End Sub

    Public Sub CheckPendingDMAs(timing As Integer, Optional specificChannel As Integer = -1)
        For ch = 0 To 3
            If specificChannel <> -1 AndAlso ch <> specificChannel Then Continue For
            Dim ctrlOff = &HBA + (ch * 12)
            Dim ctrl = CUShort(IO(ctrlOff) Or (CUShort(IO(ctrlOff + 1)) << 8))
            If (ctrl And &H8000) <> 0 Then
                Dim startTiming = (ctrl >> 12) And 3
                If startTiming = timing Then
                    QueueDMA(ch)
                End If
            End If
        Next
    End Sub

    Public Sub TriggerSoundDMA(dstAddr As UInteger)
        For ch = 1 To 2
            Dim ctrlOff = &HBA + (ch * 12)
            Dim ctrl = CUShort(IO(ctrlOff) Or (CUShort(IO(ctrlOff + 1)) << 8))
            If (ctrl And &H8000) <> 0 Then
                Dim startTiming = (ctrl >> 12) And 3
                If startTiming = 3 Then
                    If (DMADst(ch) And &HFFFFUI) = (dstAddr And &HFFFFUI) Then
                        QueueDMA(ch)
                    End If
                End If
            End If
        Next
    End Sub
End Class
