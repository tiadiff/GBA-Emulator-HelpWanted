Partial Public Class GBACore
    ' Accessi di dati della CPU durante i servizi HLE. Il tempo del bus varia con
    ' WAITCNT, MEMCNT, display e indirizzo; non usare un costo fisso per byte.
    Private Sub BiosAccess(address As UInteger, word As Boolean, Optional sequential As Boolean = False)
        If dmaQueued <> 0 Then ServiceDMA()
        AdvanceHardware(BusClocks(address, word, sequential))
    End Sub

    Private Const CopyEpilogue As Integer = 34

    Private Sub BiosCpuSet(fast As Boolean)
        Dim src = R(0)
        Dim dst = R(1)
        Dim count = CInt(R(2) And &H1FFFFFUI)
        Dim fill = (R(2) And &H1000000UI) <> 0
        Dim word = fast OrElse (R(2) And &H4000000UI) <> 0
        If Not fast Then R(3) = &H170UI
        If count = 0 OrElse (src And &HE000000UI) = 0 Then
            ' Non leggere la regione BIOS o lo spazio riservato.
            AdvanceHardware(If(fast, 81, 79) + If(count = 0, 0, 2))
            Return
        End If
        If fast Then
            BiosFastCopy(src, dst, count, fill)
            Return
        End If

        Dim size = If(word, 4UI, 2UI)
        Dim value As UInteger
        ' Scindere prologo ed epilogo: STRH può sospendere la CPU via HALTCNT.
        AdvanceHardware(If(word, 57, 59))
        For i = 0 To count - 1
            If Not fill OrElse i = 0 Then
                BiosAccess(src, word)
                If word Then
                    ' LDM ignora i due bit bassi, anche nel caso di riempimento.
                    value = Read32(BlockWordAddress(src))
                Else
                    ' LDRH dispari ruota a destra di 8 in un registro a 32 bit;
                    ' STRH conserva solo la metà bassa del risultato.
                    value = Read16(src)
                    If (src And 1UI) <> 0 Then value >>= 8
                End If
                src += size
            End If
            AdvanceHardware(If(fill, 6, 8) + If(word, 0, 1))
            BiosAccess(dst, word)
            If word Then
                Write32(dst, value)
            Else
                Write16(dst, CUShort(value))
            End If
            dst += size
        Next
        If word Then
            R(0) = src
            R(1) = dst
        End If
        Dim tail = CopyEpilogue
        If Not IsHalted AndAlso dmaQueued <> 0 Then
            ' Avvio del DMA immediato due cicli dopo la scrittura di CNT_H.
            AdvanceHardware(2)
            tail -= 2
            ServiceDMA()
        End If
        If IsHalted Then
            SuspendHleSWI(If(tail = CopyEpilogue, BiosWait.Copy, BiosWait.CopyDma))
        Else
            AdvanceHardware(tail)
        End If
    End Sub

    Private Sub BiosFastCopy(src As UInteger, dst As UInteger, count As Integer, fill As Boolean)
        ' Il blocco comprende otto parole anche per l'ultima frazione.
        ' Tutte le letture precedono le scritture (intervalli sovrapposti).
        Dim words(7) As UInteger
        AdvanceHardware(If(fill, 99, 90))
        If fill Then
            BiosAccess(src, True)
            Array.Fill(words, Read32(src))
        End If
        For start = 0 To count - 1 Step 8
            If Not fill Then
                For i = 0 To 7
                    BiosAccess(src, True, i > 0)
                    words(i) = Read32(BlockWordAddress(src))
                    src += 4UI
                Next
            End If
            AdvanceHardware(If(fill, 5, 7))
            For i = 0 To 7
                BiosAccess(dst, True, i > 0)
                Write32(dst, words(i))
                dst += 4UI
            Next
        Next
        R(0) = src
        R(1) = dst
        R(3) = words(1)
    End Sub

    Private Function BiosReadStreamByte(ByRef source As UInteger) As Integer
        BiosAccess(source, False)
        Dim value As Integer = Read8(source)
        source += 1UI
        Return value
    End Function

    Private Sub BiosLz77(halfword As Boolean)
        ' LZ77UnCompWram / LZ77UnCompVram. Si legge dalla stessa memoria in
        ' cui si sta scrivendo: una sequenza può sovrapporsi alla sua sorgente.
        Dim src = R(0)
        Dim dst = R(1)
        If (src And &HE000000UI) = 0 Then Return
        BiosAccess(src, True)
        Dim remaining = CInt(Read32(src) >> 8)
        src += 4UI
        Dim low As Integer = 0
        Dim buffered As Integer = 0
        AdvanceHardware(If(halfword, 85, 75))
        If remaining > 0 Then AdvanceHardware(1)
        While remaining > 0
            Dim flags = BiosReadStreamByte(src)
            AdvanceHardware(9)
            For bit As Integer = 7 To 0 Step -1
                If remaining = 0 Then Exit For
                Dim distance As Integer = 0
                Dim length As Integer = 1
                If (flags And (1 << bit)) <> 0 Then
                    ' Il byte alto viene letto due volte: prima la lunghezza,
                    ' poi i bit alti della distanza, con i rispettivi wait state.
                    BiosAccess(src, False)
                    length = Math.Min(remaining, (CInt(Read8(src)) >> 4) + 3)
                    Dim high = BiosReadStreamByte(src) And 15
                    distance = (high << 8) + BiosReadStreamByte(src) + 1
                    AdvanceHardware(If(halfword, 25, 22))
                    R(3) = 0UI
                End If
                For i = 1 To length
                    Dim value As Integer
                    If distance = 0 Then
                        value = BiosReadStreamByte(src)
                        AdvanceHardware(If(halfword, 20, 16))
                    Else
                        Dim fromAddr = dst + CUInt(buffered) - CUInt(distance)
                        BiosAccess(fromAddr, False)
                        value = Read8(fromAddr)
                        AdvanceHardware(If(halfword, 21, 7))
                    End If
                    If Not halfword Then
                        BiosAccess(dst, False)
                        Write8(dst, CByte(value))
                        dst += 1UI
                    ElseIf buffered = 0 Then
                        ' La VRAM non accetta due scritture a 8 bit equivalenti
                        ' a una a 16: trattenere il primo byte fino al secondo.
                        low = value
                        buffered = 1
                    Else
                        BiosAccess(dst, False)
                        Write16(dst, CUShort(low Or (value << 8)))
                        dst += 2UI
                        buffered = 0
                    End If
                Next
                remaining -= length
            Next
        End While
        R(0) = src
        R(1) = dst
        If halfword Then R(3) = If(buffered <> 0, CUInt(low), 0UI)
    End Sub
End Class
