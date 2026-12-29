Partial Public Class GBACore
    ' SWI 13h: albero di Huffman del Game Pak. Il primo ramo è il bit 31
    ' della parola little-endian; nei dati di uscita viene prima il nibble basso.
    Private Sub BiosHuffman()
        Dim src = R(0), dst = R(1)
        If (src And &HE000000UI) = 0 Then Return
        BiosAccess(src, True)
        Dim header = Read32(src)
        Dim width = CInt(header And 15UI), remaining = CInt(header >> 8)
        If (width <> 4 AndAlso width <> 8) OrElse remaining = 0 Then Return
        Dim sizeAddress = src + 4UI, root = sizeAddress + 1UI
        BiosAccess(sizeAddress, False)
        Dim treeEnd = sizeAddress + 2UI * (CUInt(Read8(sizeAddress)) + 1UI)
        src = treeEnd
        Dim mask = (1UI << width) - 1UI
        Dim stream As UInteger = 0, packed As UInteger = 0
        Dim available As Integer = 0, shift As Integer = 0
        Dim node = root
        ' Prologo, ricarica, attraversamento e foglia sono conteggiati a parte:
        ' i wait state dipendono invece dagli indirizzi effettivi del chiamante.
        BiosAccess(root, False)
        AdvanceHardware(104)
        While remaining > 0
            If available = 0 Then
                BiosAccess(src, True)
                stream = Read32(src)
                src += 4UI
                available = 32
                AdvanceHardware(9)
            End If
            Dim branch = stream >> 31
            stream <<= 1
            available -= 1
            BiosAccess(node, False)
            Dim descriptor = CUInt(Read8(node))
            Dim child = (node And Not 1UI) + 2UI * ((descriptor And 63UI) + 1UI) + branch
            If child >= treeEnd Then Return ' Un albero non valido non deve uscirne.
            ' Per ogni discesa c'è un secondo accesso alla tabella. Separare
            ' il costo del bus da quello CPU conserva le differenze ROM/EWRAM/IWRAM.
            BiosAccess(node, False)
            AdvanceHardware(15)
            If (descriptor And (&H80UI >> CInt(branch))) = 0 Then
                AdvanceHardware(10)
                node = child
            Else
                BiosAccess(child, False)
                Dim symbol = CUInt(Read8(child)) And mask
                packed = packed Or (symbol << shift)
                shift += width
                node = root
                AdvanceHardware(24)
                If shift = 32 Then
                    BiosAccess(dst, True)
                    Write32(dst, packed)
                    R(3) = packed
                    dst += 4UI
                    remaining -= 4
                    shift = 0
                    packed = 0
                End If
            End If
        End While
        R(0) = src
        R(1) = dst
    End Sub

    ' SWI 16h..18h: i campioni sono somme con riporto scartato alla larghezza
    ' del dato. Il formato VRAM a 8 bit usa due campioni per una sola STRH.
    Private Sub BiosDiffFilter(id As Integer)
        Dim src = R(0), dst = R(1)
        If (src And &HE000000UI) = 0 Then Return
        BiosAccess(src, True)
        Dim remaining = CInt(Read32(src) >> 8)
        src += 4UI
        Dim sample As UInteger = 0
        Dim unit16 = id = &H18
        R(3) = If(unit16, &HBA4UI, &H170UI)
        AdvanceHardware(If(id = &H17, 78, 76))
        If id = &H17 Then
            While remaining >= 2
                sample = (sample + CUInt(BiosReadStreamByte(src))) And &HFFUI
                Dim low = sample
                AdvanceHardware(17)
                sample = (sample + CUInt(BiosReadStreamByte(src))) And &HFFUI
                AdvanceHardware(19)
                BiosAccess(dst, False)
                Write16(dst, CUShort(low Or (sample << 8)))
                dst += 2UI
                remaining -= 2
            End While
            If remaining <> 0 Then
                ' L'ultimo byte dispari viene consumato, ma non forma una STRH.
                BiosReadStreamByte(src)
                AdvanceHardware(16)
            End If
        Else
            Dim stride = If(unit16, 2UI, 1UI)
            Dim first = True
            ' Anche con una misura dispari Diff16 completa l'ultima halfword.
            While remaining > 0
                BiosAccess(src, False)
                Dim delta As UInteger = If(unit16, CUInt(Read16(src)), CUInt(Read8(src)))
                sample += delta
                src += stride
                AdvanceHardware(11)
                BiosAccess(dst, False)
                If unit16 Then
                    Write16(dst, CUShort(sample And &HFFFFUI))
                    If Not first Then R(3) = delta
                Else
                    Write8(dst, CByte(sample And &HFFUI))
                End If
                first = False
                dst += stride
                remaining -= CInt(stride)
            End While
        End If
        R(0) = src
        R(1) = dst
    End Sub
End Class
