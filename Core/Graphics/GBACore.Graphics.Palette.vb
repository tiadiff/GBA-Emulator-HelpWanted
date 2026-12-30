Imports System.IO

Partial Public Class GBACore
    ' Nel render differito basta conservare quando cambia una voce, non una
    ' copia di tutta la palette ad ogni dot. Le fasi pari leggono il primo
    ' layer; le dispari il secondo, due clock dopo. L'indice 0 è il backdrop.
    Private Const PaletteToken As Integer = &H8000
    Private Const PalettePhases As Integer = 480
    Private Const PramEntries As Integer = 512
    Private Const MaxPaletteRow As Integer = (PalettePhases - 1) * PramEntries
    Private Const MaxSavedPaletteEvents As Integer = 524288
    Private Structure PaletteChange
        Public Phase, Entry, Before, Value As UShort
    End Structure
    Private ReadOnly palChanges(159)() As PaletteChange
    Private ReadOnly palCounts(159) As Integer
    Private ReadOnly palWork(PramEntries - 1) As UShort

    Private Sub ReservePaletteChanges(y As Integer, n As Integer)
        Dim old = palChanges(y)
        If old IsNot Nothing AndAlso old.Length >= n Then Return
        Dim capacity = Math.Min(MaxPaletteRow, Math.Max(n, If(old Is Nothing, 8, old.Length * 2)))
        Array.Resize(palChanges(y), capacity)
    End Sub

    Private Sub StorePaletteHalf(offset As Integer, value As UShort)
        Dim old = CUShort(PaletteRAM(offset) Or (CUShort(PaletteRAM(offset + 1)) << 8))
        If old = value Then Return
        PaletteRAM(offset) = CByte(value And &HFFUS)
        PaletteRAM(offset + 1) = CByte(value >> 8)
        Dim y = InternalVCount
        If y >= 160 Then Return
        Dim phase = (CycleCount - WindowLayerPhase + 1) >> 1
        If phase >= PalettePhases Then Return
        If phase <= 0 Then
            Dim at = 1024 * y + offset
            linePalettes(at) = PaletteRAM(offset)
            linePalettes(at + 1) = PaletteRAM(offset + 1)
            Return
        End If
        old = old And &H7FFFUS
        value = value And &H7FFFUS ' Il mixer corrente usa BGR555; la RAM conserva tutti i 16 bit.
        If old = value Then Return
        Dim entry = CUShort(offset >> 1), n = palCounts(y), row = palChanges(y)
        For j = n - 1 To 0 Step -1
            If row(j).Phase <> phase Then Exit For
            If row(j).Entry <> entry Then Continue For
            If row(j).Before = value Then
                ' Stessa fase: le voci diverse possono essere scambiate senza
                ' modificare il risultato di alcun campionamento.
                row(j) = row(n - 1)
                palCounts(y) = n - 1
            Else
                row(j).Value = value
            End If
            Return
        Next
        ReservePaletteChanges(y, n + 1)
        palChanges(y)(n) = New PaletteChange With {.Phase = CUShort(phase), .Entry = entry, .Before = old, .Value = value}
        palCounts(y) = n + 1
    End Sub

    ' Scrittura temporizzata CPU/DMA/HLE: su PRAM il bus è largo 16 bit.
    ' Il debugger invece scrive entrambe le metà al suo orologio corrente.
    Private Sub TimedWordStore(address As UInteger, value As UInteger, clocks As Integer)
        If (address >> 24) <> 5 Then
            AdvanceHardware(clocks)
            Write32(address, value)
            Return
        End If
        Dim offset = CInt(address And &H3FCUI)
        AdvanceHardware(clocks - 1)
        StorePaletteHalf(offset, CUShort(value And &HFFFFUI))
        AdvanceHardware(1)
        StorePaletteHalf(offset + 2, CUShort(value >> 16))
        OpenBus = value
    End Sub

    Private Sub ResetPaletteLine(y As Integer)
        palCounts(y) = 0
        Array.Copy(PaletteRAM, 0, linePalettes, y * 1024, 1024)
    End Sub

    Private Function LineColor(y As Integer, offset As Integer) As UShort
        If palCounts(y) <> 0 Then Return CUShort(PaletteToken Or (offset >> 1))
        Dim address = y * 1024 + offset
        Return CUShort(linePalettes(address) Or ((CUShort(linePalettes(address + 1)) And 127US) << 8))
    End Function

    Private Sub ResolvePaletteLine(y As Integer)
        ' I colori diretti dei modi bitmap 3 e 5 non consultano PRAM. La
        ' decisione di miscelare resta in ResolveLineColors, non nel sampler.
        Buffer.BlockCopy(linePalettes, y * 1024, palWork, 0, 1024)
        Dim row = palChanges(y), n = palCounts(y), cursor As Integer = 0
        For x = 0 To 239
            Dim pos = y * 240 + x, phase = x * 2
            While cursor < n AndAlso row(cursor).Phase <= phase
                palWork(row(cursor).Entry) = row(cursor).Value
                cursor += 1
            End While
            Dim top = frontPixels(pos)
            If (top And PaletteToken) <> 0 Then
                frontPixels(pos) = (top And Not &HFFFF) Or CInt(palWork(top And 511) And &H7FFFUS)
            End If
            While cursor < n AndAlso row(cursor).Phase = phase + 1
                palWork(row(cursor).Entry) = row(cursor).Value
                cursor += 1
            End While
            Dim lower = behindPixels(pos)
            If (lower And PaletteToken) <> 0 Then
                behindPixels(pos) = (lower And Not &HFFFF) Or CInt(palWork(lower And 511) And &H7FFFUS)
            End If
        Next
    End Sub

    Private Function RequiresPaletteSlot() As Boolean
        Return palCounts.Any(Function(n) n <> 0)
    End Function

    Private Sub TransferPaletteRaster(state As StateStream)
        state.Tag(&H314C4150UI) ' PAL1
        Dim total As Integer = 0
        Dim seen(PramEntries - 1) As UShort
        For y = 0 To 159
            Dim n = palCounts(y)
            state.Field(n)
            If n < 0 OrElse n > MaxPaletteRow OrElse n > MaxSavedPaletteEvents - total Then
                Throw New InvalidDataException("Troppi cambi di palette nello stato.")
            End If
            total += n
            If state.Reading Then
                palCounts(y) = n
                If n > 0 Then
                    ReservePaletteChanges(y, n)
                    Buffer.BlockCopy(linePalettes, y * 1024, palWork, 0, 1024)
                    Array.Clear(seen)
                End If
            End If
            Dim previousPhase As Integer = 0
            For j = 0 To n - 1
                Dim change = palChanges(y)(j)
                Dim phase = change.Phase, bank = CByte(change.Entry >> 1)
                Dim bits = CUShort((CUInt(change.Entry And 1US) << 15) Or change.Value)
                state.Field(phase)
                state.Field(bank)
                state.Field(bits)
                If state.Reading Then
                    Dim entry = CUShort(2 * CInt(bank) + (bits >> 15)), value = CUShort(bits And &H7FFFUS)
                    Dim before = CUShort(palWork(entry) And &H7FFFUS)
                    Dim ahead = y = InternalVCount AndAlso phase > ((CycleCount - WindowLayerPhase + 1) >> 1)
                    If phase = 0 OrElse phase >= PalettePhases OrElse phase < previousPhase OrElse ahead OrElse
                        seen(entry) = phase OrElse before = value Then
                        Throw New InvalidDataException("Transizione di palette non valida nello stato.")
                    End If
                    seen(entry) = phase
                    palWork(entry) = value
                    palChanges(y)(j) = New PaletteChange With {.Phase = phase, .Entry = entry, .Before = before, .Value = value}
                    previousPhase = phase
                End If
            Next
        Next
    End Sub
End Class
