Imports System.IO
Imports System.Security.Cryptography

Partial Public Class GBACore
    Public Enum BackupMediaType
        None
        EEPROM
        SRAM
        FLASH
        FLASH512
        FLASH1M
    End Enum

    ' Scrivere prima nella stessa directory: un errore non tronca l'ultimo file valido.
    Private Shared Sub WriteAtomic(destination As String, bytes As Byte(), Optional replace As Boolean = True)
        Dim target = Path.GetFullPath(destination)
        Dim temporary = target & "." & Guid.NewGuid().ToString("N") & ".tmp"
        Dim created = False
        Try
            Using stream As New FileStream(temporary, FileMode.CreateNew, FileAccess.Write, FileShare.None)
                created = True
                stream.Write(bytes, 0, bytes.Length)
                stream.Flush(True)
            End Using
            ' Windows può negare brevemente la sostituzione anche dopo Flush e Close.
            ' Ritentare solo il rename dello stesso file già sincronizzato: mai
            ' eliminare il salvataggio esistente, neppure in caso di lock persistente.
            For attempt = 0 To 4
                Try
                    File.Move(temporary, target, overwrite:=replace)
                    Exit For
                Catch ex As Exception When attempt < 4 AndAlso
                    (TypeOf ex Is IOException OrElse TypeOf ex Is UnauthorizedAccessException) AndAlso
                    ((ex.HResult And &HFFFF) = 5 OrElse (ex.HResult And &HFFFF) = 32 OrElse (ex.HResult And &HFFFF) = 33)
                    Threading.Thread.Sleep(10 << attempt)
                End Try
            Next
            created = False
        Finally
            If created Then File.Delete(temporary)
        End Try
    End Sub

    Private Shared Function ReadBounded(path As String, limit As Integer) As Byte()
        Using stream As New FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
            If stream.Length < 1 OrElse stream.Length > limit Then
                Throw New InvalidDataException("Dimensione del file non valida.")
            End If
            Dim data(CInt(stream.Length) - 1) As Byte
            stream.ReadExactly(data, 0, data.Length)
            Return data
        End Using
    End Function

    ' Alcuni emulatori riempiono i file SRAM/Flash fino a 64 o 128 KiB.
    ' Conservare i byte aggiuntivi sul disco, non sulla cartuccia emulata.
    Private batteryTemplate As Byte()
    Private rawBatteryDirty As Boolean

    Private Sub MarkRawBatteryWrite()
        rawBatteryDirty = True
        BatteryModified = True
    End Sub

    Private Sub ClearBatteryChanges()
        rawBatteryDirty = False
        rtc.Dirty = False
        BatteryModified = False
    End Sub

    Private Function BatteryData() As Byte()
        Select Case CartBackupType
            Case BackupMediaType.SRAM
                Return SRAM
            Case BackupMediaType.EEPROM
                Return EEPROMData
            Case BackupMediaType.FLASH, BackupMediaType.FLASH512, BackupMediaType.FLASH1M
                Return FlashData
            Case Else
                Return Nothing
        End Select
    End Function

    Private Function BatteryLength(data As Byte()) As Integer
        If CartBackupType = BackupMediaType.FLASH OrElse CartBackupType = BackupMediaType.FLASH512 Then Return 65536
        If CartBackupType = BackupMediaType.EEPROM AndAlso eepromSize <> 0 Then Return eepromSize
        Return data.Length
    End Function

    Private Shared Function OptionalBattery(path As String, limit As Integer) As Byte()
        Try
            Return ReadBounded(path, limit)
        Catch ex As FileNotFoundException
            Return Nothing ' Prima partita.
        End Try
    End Function

    Public Sub LoadBattery(savPath As String)
        If multiWire IsNot Nothing AndAlso multiWire.HasCartridgeArchive Then Throw New InvalidOperationException("Archivio di gruppo attivo: nessun accesso al salvataggio singolo.")
        Dim target = BatteryData()
        Dim bytes = If(target Is Nothing, Nothing, OptionalBattery(savPath, FlashData.Length))
        Dim size As Integer = 0
        If bytes IsNot Nothing Then
            size = BatteryLength(target)
            If CartBackupType = BackupMediaType.EEPROM AndAlso eepromSize = 0 AndAlso
                (bytes.Length = 512 OrElse bytes.Length = 8192) Then size = bytes.Length
            Dim padded = size >= SRAM.Length AndAlso size < bytes.Length AndAlso
                         (bytes.Length = 65536 OrElse bytes.Length = 131072)
            If bytes.Length <> size AndAlso Not padded Then
                Throw New InvalidDataException($"Dimensione del salvataggio non compatibile con {CartBackupType}.")
            End If
        End If
        If rtc.Present Then
            Dim sidecar = OptionalBattery(Path.ChangeExtension(savPath, ".rtc"), 128)
            If sidecar IsNot Nothing Then
                Using reader As New BinaryReader(New MemoryStream(sidecar, writable:=False))
                    rtc.Battery(New StateStream(reader), cartridgeId)
                End Using
            End If
        End If
        If bytes IsNot Nothing Then
            If CartBackupType = BackupMediaType.EEPROM Then
                eepromUnprobedImage = eepromSize = 0 AndAlso size = 8192
                eepromSize = size
            End If
            Array.Copy(bytes, target, size)
            batteryTemplate = If(bytes.Length > size OrElse eepromUnprobedImage, bytes, Nothing)
        End If
        ClearBatteryChanges()
    End Sub

    Public Sub SaveBattery(savPath As String)
        If multiWire IsNot Nothing AndAlso multiWire.HasCartridgeArchive Then Throw New InvalidOperationException("Archivio di gruppo attivo: nessun accesso al salvataggio singolo.")
        Dim data = BatteryData()
        If data IsNot Nothing AndAlso (CartBackupType <> BackupMediaType.EEPROM OrElse eepromSize <> 0) Then
            Dim size = BatteryLength(data)
            Dim bytes = If(batteryTemplate IsNot Nothing AndAlso batteryTemplate.Length > size,
                           DirectCast(batteryTemplate.Clone(), Byte()), New Byte(size - 1) {})
            Array.Copy(data, bytes, size)
            WriteAtomic(savPath, bytes)
        End If
        If rtc.Present AndAlso rtc.Dirty Then
            Using buffer As New MemoryStream()
                Using writer As New BinaryWriter(buffer)
                    rtc.Battery(New StateStream(writer), cartridgeId)
                    WriteAtomic(Path.ChangeExtension(savPath, ".rtc"), buffer.ToArray())
                End Using
            End Using
            rtc.Dirty = False
        End If
        ClearBatteryChanges()
    End Sub

    Private Shared ReadOnly SlotMagic As Byte() = Text.Encoding.ASCII.GetBytes("VBGASLOT")
    Private Const SlotVersion As Integer = 6
    Private Const PaletteSlotVersion As Integer = 5
    Private Const BlendSlotVersion As Integer = 4
    Private Const MaxSlotBytes As Integer = 4 * 1024 * 1024
    Private Const WindowSlotVersion As Integer = 3
    Private Const DigestSize As Integer = 32
    Private Const ClockStateV1 As UInteger = &H314B4C43UI ' CLK1
    Private Const HleStateV1 As UInteger = &H31454C48UI ' HLE1
    Private cartridgeId(DigestSize - 1) As Byte

    Private Function FirmwareId() As Byte()
        Return If(UseBIOS, SHA256.HashData(BIOS), New Byte(DigestSize - 1) {})
    End Function

    Public Sub SaveState(path As String)
        CheckPairAccess(allowJoySlot:=True)
        WriteAtomic(path, EncodeSlot())
    End Sub

    Private Function EncodeSlot() As Byte()
        If APU Is Nothing Then Throw New InvalidOperationException("Nessuna partita da salvare.")
        Using stream As New MemoryStream(1024 * 1024)
            Using writer As New BinaryWriter(stream)
                ' Non promuovere inutilmente i vecchi giochi al nuovo formato.
                Dim version = If(clockStopped, SlotVersion, If(RequiresPaletteSlot(), PaletteSlotVersion,
                                 If(RequiresBlendSlot(), BlendSlotVersion, WindowSlotVersion)))
                writer.Write(SlotMagic)
                writer.Write(version)
                writer.Write(cartridgeId)
                writer.Write(FirmwareId())
                TransferState(New StateStream(writer), legacy:=False, version:=version)
                If stream.Length + DigestSize > MaxSlotBytes Then Throw New InvalidDataException("Stato troppo grande: il file precedente è stato conservato.")
                Using sha = SHA256.Create()
                    writer.Write(sha.ComputeHash(stream.GetBuffer(), 0, CInt(stream.Length)))
                End Using
                Return stream.ToArray()
            End Using
        End Using
    End Function

    ' Il file è già in memoria: verifica su un core provvisorio senza ROM e
    ' conserva i limiti del payload per applicare gli stessi byte senza riaprire il file.
    Private NotInheritable Class PreparedSlot
        Public Data, RomId, BiosId As Byte()
        Public Size, Start, Version As Integer
        Public Legacy As Boolean
        Public Staged As GBACore
    End Class

    Public Sub LoadState(path As String)
        CheckPairAccess(allowJoySlot:=True)
        ApplySlot(PrepareSlot(ReadBounded(path, MaxSlotBytes), Me))
    End Sub

    ' Solo l'anteprima di un checkpoint può leggere senza una cartuccia già caricata.
    ' Al ripristino si ricontrollano sempre i byte dei GBA effettivi.
    Private Shared Function PrepareSlot(bytes As Byte(), machine As GBACore, Optional embedded As Boolean = False) As PreparedSlot
        If Not embedded Then ArgumentNullException.ThrowIfNull(machine)
        Dim legacy = Not bytes.Take(SlotMagic.Length).SequenceEqual(SlotMagic)
        If legacy AndAlso (embedded OrElse bytes.Take(PairMagic.Length).SequenceEqual(PairMagic) OrElse
                           bytes.Take(GroupMagic.Length).SequenceEqual(GroupMagic) OrElse
                           bytes.Take(LinkBatteryMagic.Length).SequenceEqual(LinkBatteryMagic)) Then
            Throw New InvalidDataException("Formato non compatibile con uno slot individuale.")
        End If
        Dim size = bytes.Length
        If Not legacy Then
            size -= DigestSize
            If size < SlotMagic.Length + 4 + 2 * DigestSize Then Throw New InvalidDataException("Stato incompleto.")
            Using sha = SHA256.Create()
                If Not sha.ComputeHash(bytes, 0, size).SequenceEqual(bytes.Skip(size)) Then
                    Throw New InvalidDataException("Stato danneggiato o incompleto.")
                End If
            End Using
        End If

        Using stream As New MemoryStream(bytes, 0, size, writable:=False)
            Using reader As New BinaryReader(stream)
                Dim version As Integer = 0
                Dim romId As Byte() = Nothing, biosId As Byte() = Nothing
                If Not legacy Then
                    stream.Position = SlotMagic.Length
                    version = reader.ReadInt32()
                    If version < 1 OrElse version > SlotVersion Then Throw New InvalidDataException("Versione dello stato non supportata.")
                    If embedded AndAlso version < WindowSlotVersion Then Throw New InvalidDataException("Slot multiplayer incompleto.")
                    romId = reader.ReadBytes(DigestSize)
                    biosId = reader.ReadBytes(DigestSize)
                    If machine IsNot Nothing AndAlso Not romId.SequenceEqual(machine.cartridgeId) Then
                        Throw New InvalidDataException("Lo stato appartiene a un'altra ROM.")
                    End If
                    If machine IsNot Nothing AndAlso Not biosId.SequenceEqual(machine.FirmwareId()) Then
                        Throw New InvalidDataException("Lo stato richiede lo stesso BIOS o la stessa modalità HLE.")
                    End If
                End If
                ' Il primo passaggio non tocca la partita attiva, neanche se un vecchio
                ' slot senza checksum è troncato a metà della RAM o di una periferica.
                Dim start = stream.Position
                Dim staging As New GBACore(Array.Empty(Of Byte)())
                If machine IsNot Nothing Then
                    staging.rtc.Present = machine.rtc.Present
                    staging.ClockSource = machine.ClockSource
                    staging.eepromSize = machine.eepromSize
                End If
                staging.APU = New GBA_APU(staging, playAudio:=False)
                staging.TransferState(New StateStream(reader, inspecting:=machine Is Nothing), legacy, version)
                If stream.Position <> stream.Length Then Throw New InvalidDataException("Dati imprevisti nello stato.")
                If machine IsNot Nothing Then
                    If staging.CartBackupType <> machine.CartBackupType Then Throw New InvalidDataException("Tipo di backup non compatibile.")
                    If version >= 2 AndAlso machine.eepromSize <> 0 AndAlso staging.eepromSize <> 0 AndAlso
                        staging.eepromSize <> machine.eepromSize AndAlso Not machine.eepromUnprobedImage Then
                        Throw New InvalidDataException("Capacità EEPROM dello stato non compatibile.")
                    End If
                End If
                Return New PreparedSlot With {
                    .Data = bytes, .RomId = romId, .BiosId = biosId, .Size = size, .Start = CInt(start), .Legacy = legacy,
                    .Version = version, .Staged = staging
                }
            End Using
        End Using
    End Function

    Private Sub ApplySlot(slot As PreparedSlot)
        Using stream As New MemoryStream(slot.Data, 0, slot.Size, writable:=False), reader As New BinaryReader(stream)
            stream.Position = slot.Start
            If APU Is Nothing Then APU = New GBA_APU(Me, playAudio:=False)
            TransferState(New StateStream(reader), slot.Legacy, slot.Version)
        End Using
        ' Un rewind dello slot non deve riscrivere automaticamente il salvataggio della cartuccia.
        ClearBatteryChanges()
        APU.WaveProvider.ClearBuffer()
        If Not clockStopped Then Array.Clear(FramePixels)
        Array.Clear(WinMaskCache)
        Array.Clear(ObjWinPixelsCache)
    End Sub

    ' Conserva l'ordine del formato storico fino a IsHalted. Le versioni successive
    ' hanno aggiunto i latch del bus, il clock e la continuazione delle SWI.
    Private Sub TransferState(state As StateStream, legacy As Boolean, version As Integer)
        For Each data As Array In {WRAM, IRAM, PaletteRAM, VRAM, OAM, IO, SRAM, EEPROMData, FlashData}
            state.Block(data)
        Next
        For Each bank As Array In New Array() {
            UserRegs, FIQRegs, SVCRegs, ABTRegs, IRQRegs, UNDRegs, SPSRs,
            TM_Counter, TM_Reload, TM_Control, TM_Ticks, DMASrc, DMADst
        }
            state.Block(bank)
        Next
        state.Field(CPSR)
        state.Field(ExePC)
        ' Ripristino dei pin, non un nuovo evento fisico: non invocare il setter.
        state.Field(keyInput)
        If state.Reading Then
            keyInput = keyInput And KeyBits
            IO(&H133) = IO(&H133) And &HC3
        End If
        state.Field(InternalVCount)
        state.Field(CycleCount)
        state.Field(WaitCnt)
        state.Field(MemCtrl)
        state.Field(EEPROMAddress)
        state.Field(FlashState)
        state.Field(FlashBank)
        Dim backup = CInt(CartBackupType)
        state.Field(backup)
        state.Field(IsHalted)
        If state.Reading Then
            If backup < 0 OrElse backup > CInt(BackupMediaType.FLASH1M) OrElse
                FlashBank < 0 OrElse FlashBank > 1 OrElse FlashState < 0 OrElse FlashState > 8 OrElse
                InternalVCount < 0 OrElse InternalVCount >= 228 OrElse CycleCount < 0 OrElse CycleCount >= LineClocks Then
                Throw New InvalidDataException("Registri dello stato non validi.")
            End If
            CartBackupType = CType(backup, BackupMediaType)
            clockStopped = False ' I formati precedenti non memorizzavano STOP.
            dmaActive = 0
            suspendedSwi = Nothing
            captureRunning = False
            HLECounter = 0
            HLEStates.Clear()
            frameReady = False
        End If
        If legacy AndAlso state.AtEnd Then
            biosLatch = 0
            Array.Clear(DMALatch)
        Else
            state.Field(biosLatch)
            state.Block(DMALatch)
        End If
        If version < 2 Then
            eepromCursor = 68
            eepromReadyAt = 0
            EEPROMAddress = EEPROMAddress And &H1FF8
            rtc.ResetPorts()
        End If
        TransferClock(state, legacy)
        If legacy Then
            ' Non esiste una fase audio nei vecchi slot. Ricostruire almeno il
            ' routing dai registri, senza continuare la musica della partita attuale.
            ResetLineCaches()
            APU.Reset()
            For offset = &H60 To &H84 Step 2
                WriteSoundControl(offset, ReadIO16(CUInt(offset)), True)
            Next
            If ReadIO16(&H88) <> 0 Then WriteSoundControl(&H88, ReadIO16(&H88), True)
            Return
        End If
        TransferHleCalls(state)
        APU.TransferState(state)
        TransferDisplay(state)
        If version >= 2 Then TransferCartridge(state)
        If version >= 3 Then
            TransferWindowRaster(state)
        ElseIf state.Reading Then
            RestoreOldWindowRaster()
        End If
        If version >= 4 Then
            TransferBlendRaster(state)
        ElseIf state.Reading Then
            Array.Clear(blendCounts)
        End If
        If version >= 5 Then
            TransferPaletteRaster(state)
        ElseIf state.Reading Then
            Array.Clear(palCounts)
        End If
        If version >= 6 Then
            state.Tag(&H31505453UI) ' STP1: lo slot è stato preso con il clock fermo.
            If Not IsHalted Then Throw New InvalidDataException("Stato STOP incoerente.")
            ' Non c'è un nuovo VBlank da cui ricostruire il display durante STOP.
            state.Block(FramePixels)
            If state.Reading Then clockStopped = True
        End If
    End Sub

    Private Sub TransferClock(state As StateStream, legacy As Boolean)
        If legacy AndAlso state.AtEnd Then
            masterClock = CLng(InternalVCount) * LineClocks + CycleCount
            irqReady = Long.MaxValue
            lcdIrqMask = 0
            lcdIrqAt = 0
            pendingTimers = 0
            Array.Clear(pendingTimerValue)
            pipelineEmpty = True
            BreakFetchSequence()
            OpenBus = 0
            dmaQueued = 0
            dmaOnBus = False
            Array.Clear(dmaReadyAt)
            For i = 0 To 3
                DMACurrentCount(i) = DmaCount(i)
            Next
            ReloadBGAffineRegisters()
            Return
        End If
        state.Tag(ClockStateV1)
        state.Field(masterClock)
        state.Field(irqReady)
        state.Field(lcdIrqMask)
        state.Field(lcdIrqAt)
        state.Field(pendingTimers)
        state.Block(pendingTimerValue)
        state.Field(pipelineEmpty)
        state.Field(fetchSequential)
        state.Field(prefetchClocks)
        state.Field(OpenBus)
        state.Field(dmaQueued)
        state.Field(dmaOnBus)
        For i = 0 To 3
            state.Field(DMACurrentCount(i))
            state.Field(dmaReadyAt(i))
        Next
        state.Field(BG2InternalX)
        state.Field(BG2InternalY)
        state.Field(BG3InternalX)
        state.Field(BG3InternalY)
        If legacy AndAlso state.AtEnd Then Return
        state.Field(captureRunning)
        If legacy AndAlso state.AtEnd Then Return
        state.Tag(HleStateV1)
        Dim kind = CByte(suspendedSwi.Kind)
        state.Field(kind)
        If kind > CByte(BiosWait.CopyDma) Then Throw New InvalidDataException("Attesa BIOS sconosciuta.")
        If state.Reading Then suspendedSwi.Kind = CType(kind, BiosWait)
        state.Field(suspendedSwi.ReturnPC)
        state.Field(suspendedSwi.ReturnStatus)
        state.Field(suspendedSwi.Mask)
    End Sub

    Private Sub TransferHleCalls(state As StateStream)
        state.Field(HLECounter)
        Dim count = HLEStates.Count
        state.Field(count)
        If count < 0 OrElse count > 1024 Then Throw New InvalidDataException("Stack HLE non valido.")
        Dim addresses = HLEStates.Keys.OrderBy(Function(key) key).ToArray()
        For i = 0 To count - 1
            Dim address As UInteger = If(state.Reading, 0UI, addresses(i))
            Dim entry As HLEState = If(state.Reading, Nothing, HLEStates(address))
            state.Field(address)
            state.Field(entry.ReturnCPSR)
            state.Field(entry.ReturnPC)
            state.Field(entry.ReturnThumb)
            If state.Reading Then
                If address < &HF0000000UI OrElse Not HLEStates.TryAdd(address, entry) Then
                    Throw New InvalidDataException("Ritorno HLE non valido.")
                End If
            End If
        Next
    End Sub

    ' Il renderer ricostruisce un frame al VBlank usando i registri e le palette
    ' campionati per riga. In pausa nel debugger possono esserci righe già acquisite.
    Private Sub TransferDisplay(state As StateStream)
        For Each data As Array In New Array() {
            bgHistory, linePalettes, blendControl, blendAlpha, blendY, swapGreen,
            BG2X_Line, BG2Y_Line, BG2PA_Line, BG2PB_Line, BG2PC_Line, BG2PD_Line,
            BG3X_Line, BG3Y_Line, BG3PA_Line, BG3PB_Line, BG3PC_Line, BG3PD_Line,
            WIN0H_Line, WIN1H_Line, WIN0V_Line, WIN1V_Line, WININ_Line, WINOUT_Line,
            MOSAIC_Line, DISPCNT_Line, BG0CNT_Line, BG1CNT_Line, BG2CNT_Line, BG3CNT_Line,
            BG0HOFS_Line, BG0VOFS_Line, BG1HOFS_Line, BG1VOFS_Line,
            BG2HOFS_Line, BG2VOFS_Line, BG3HOFS_Line, BG3VOFS_Line
        }
            state.Block(data)
        Next
        state.Field(oamDirty)
        state.Field(oamBands)
        If oamBands < 0 OrElse oamBands > 160 Then Throw New InvalidDataException("Numero di bande OBJ non valido.")
        For i = 0 To oamBands - 1
            state.Field(oamStart(i))
            If oamStart(i) < 0 OrElse oamStart(i) >= 160 OrElse (i > 0 AndAlso oamStart(i) <= oamStart(i - 1)) Then
                Throw New InvalidDataException("Banda OBJ non valida.")
            End If
            If oamSnapshots(i) Is Nothing Then oamSnapshots(i) = New Byte(1023) {}
            state.Block(oamSnapshots(i))
        Next
        If state.Reading Then oamStart(oamBands) = 160
    End Sub

    ' Ogni campo è elencato una sola volta, nello stesso ordine per lettura e scrittura.
    Friend NotInheritable Class StateStream
        Private ReadOnly input As BinaryReader
        Private ReadOnly output As BinaryWriter
        Public ReadOnly Reading, Inspecting As Boolean

        Public Sub New(reader As BinaryReader, Optional inspecting As Boolean = False)
            input = reader
            Reading = True
            Me.Inspecting = inspecting
        End Sub

        Public Sub New(writer As BinaryWriter)
            output = writer
        End Sub

        Public ReadOnly Property AtEnd As Boolean
            Get
                Return Reading AndAlso input.BaseStream.Position = input.BaseStream.Length
            End Get
        End Property

        Public Sub Tag(expected As UInteger)
            Dim actual = expected
            Field(actual)
            If actual <> expected Then Throw New InvalidDataException("Sezione dello stato non valida.")
        End Sub

        ' Array di primitivi a dimensioni fisse, nell'ordine little-endian dello slot originale.
        Public Sub Block(data As Array)
            Dim bytes = TryCast(data, Byte())
            If bytes Is Nothing Then
                bytes = New Byte(Buffer.ByteLength(data) - 1) {}
                If Not Reading Then Buffer.BlockCopy(data, 0, bytes, 0, bytes.Length)
            End If
            If Reading Then
                input.BaseStream.ReadExactly(bytes, 0, bytes.Length)
                If bytes IsNot data Then Buffer.BlockCopy(bytes, 0, data, 0, bytes.Length)
            Else
                output.Write(bytes)
            End If
        End Sub

        Public Sub Field(ByRef value As Integer)
            If Reading Then value = input.ReadInt32() Else output.Write(value)
        End Sub

        Public Sub Field(ByRef value As UInteger)
            If Reading Then value = input.ReadUInt32() Else output.Write(value)
        End Sub

        Public Sub Field(ByRef value As UShort)
            If Reading Then value = input.ReadUInt16() Else output.Write(value)
        End Sub

        Public Sub Field(ByRef value As Long)
            If Reading Then value = input.ReadInt64() Else output.Write(value)
        End Sub

        Public Sub Field(ByRef value As Boolean)
            If Reading Then value = input.ReadBoolean() Else output.Write(value)
        End Sub

        Public Sub Field(ByRef value As SByte)
            If Reading Then value = input.ReadSByte() Else output.Write(value)
        End Sub

        Public Sub Field(ByRef value As Byte)
            If Reading Then value = input.ReadByte() Else output.Write(value)
        End Sub

        Public Sub Field(ByRef value As Single)
            If Reading Then value = input.ReadSingle() Else output.Write(value)
        End Sub

        Public Sub Field(ByRef value As Double)
            If Reading Then value = input.ReadDouble() Else output.Write(value)
        End Sub
    End Class
End Class
