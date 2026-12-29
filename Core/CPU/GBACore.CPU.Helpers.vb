Partial Public Class GBACore
    ' LDM non ruota le parole; la SRAM seleziona comunque il byte all'indirizzo originale.
    Private Shared Function BlockWordAddress(address As UInteger) As UInteger
        Return If((address >> 25) = 7, address, address And Not 3UI)
    End Function

    Private Function LoadBlockWord(address As UInteger) As UInteger
        Return CpuRead32(BlockWordAddress(address))
    End Function

    ' ARM7TDMI: su indirizzi dispari LDRH ruota il dato a 32 bit,
    ' mentre LDRSH legge e propaga il segno del singolo byte.
    Private Function LoadHalfword(address As UInteger) As UInteger
        Dim value As UInteger = CpuRead16(address)
        If (address And 1UI) = 0 Then Return value
        Return (value >> 8) Or (value << 24)
    End Function

    Private Function LoadSignedHalfword(address As UInteger) As UInteger
        If (address And 1UI) <> 0 Then Return CUInt(CSByte(CpuRead8(address)))
        Return CUInt(CShort(CpuRead16(address)))
    End Function

    Private Function GetR15() As UInteger
        Return ExePC + If(ThumbMode, 4UI, 8UI)
    End Function

    Private Sub ShiftC(value As UInteger, shiftType As Integer, amount As Integer, ByRef carryOut As Boolean, ByRef result As UInteger)
        If amount = 0 Then
            Select Case shiftType
                Case 0 : result = value ' LSL #0
                Case 1 : carryOut = (value And &H80000000UI) <> 0 : result = 0 ' LSR #32
                Case 2 : carryOut = (value And &H80000000UI) <> 0 : result = If(carryOut, &HFFFFFFFFUI, 0UI) ' ASR #32
                Case 3 ' RRX
                    Dim oldC = carryOut
                    carryOut = (value And 1UI) <> 0
                    result = (value >> 1) Or If(oldC, &H80000000UI, 0UI)
            End Select
        Else
            Select Case shiftType
                Case 0 ' LSL
                    If amount >= 32 Then
                        carryOut = If(amount = 32, (value And 1UI) <> 0, False)
                        result = 0
                    Else
                        carryOut = ((value << (amount - 1)) And &H80000000UI) <> 0
                        result = value << amount
                    End If
                Case 1 ' LSR
                    If amount >= 32 Then
                        carryOut = If(amount = 32, (value And &H80000000UI) <> 0, False)
                        result = 0
                    Else
                        carryOut = ((value >> (amount - 1)) And 1UI) <> 0
                        result = value >> amount
                    End If
                Case 2 ' ASR
                    Dim isNeg = (value And &H80000000UI) <> 0
                    If amount >= 32 Then
                        carryOut = isNeg
                        result = If(isNeg, &HFFFFFFFFUI, 0UI)
                    Else
                        carryOut = ((value >> (amount - 1)) And 1UI) <> 0
                        If isNeg Then
                            result = (value >> amount) Or (CUInt(&HFFFFFFFFUL) << (32 - amount))
                        Else
                            result = value >> amount
                        End If
                    End If
                Case 3 ' ROR
                    amount = amount Mod 32
                    If amount = 0 Then
                        carryOut = (value And &H80000000UI) <> 0
                        result = value
                    Else
                        carryOut = ((value >> (amount - 1)) And 1UI) <> 0
                        result = (value >> amount) Or (value << (32 - amount))
                    End If
            End Select
        End If
    End Sub

    ' ARM7TDMI: il flag C di MUL[S] non è il riporto del prodotto finale.
    ' È un bit del vettore dei riporti prima dell'ultima somma. Modello Booth
    ' radix-4 con addizionatori carry-save: https://bmchtech.github.io/post/multiply/
    Private Shared Function MultiplyCarry(rm As UInteger, rs As UInteger, accumulator As ULong,
                                          iterations As Integer, longResult As Boolean,
                                          signedOp As Boolean) As Boolean
        Dim x = If(signedOp, CULng(CLng(CInt(rm))), CULng(rm))
        Dim digits = If(signedOp, CULng(CLng(CInt(rs))), CULng(rs))
        Dim partialSum = accumulator >> 1
        Dim carries = If((rs And 1UI) = 0, 0UL, Not x)
        Dim upper = accumulator >> 34
        Const mask33 As ULong = &H1FFFFFFFFUL

        ' Per MUL completo il bit 31 è già la correzione di segno dell'ultima cifra.
        If Not longResult AndAlso iterations = 4 Then
            Dim last = (digits >> 30) And 7UL
            Return last >= 4 AndAlso last <= 6
        End If

        For stage As Integer = 1 To iterations * 4
            Dim term As ULong
            Select Case digits And 7UL
                Case 1, 2 : term = x
                Case 3 : term = x << 1
                Case 4 : term = Not (x << 1)
                Case 5, 6 : term = Not x
                Case Else : term = 0
            End Select
            digits >>= 2
            ' I due bit bassi escono dall'array a ogni stadio. In alto entrano
            ' i due bit successivi dell'accumulatore e le estensioni di segno.
            Dim majority = (partialSum And carries) Or ((partialSum Xor carries) And term)
            Dim high = (upper And 1UL) + ((Not carries >> 32) And 1UL) + ((Not term >> 33) And 1UL)
            partialSum = (((partialSum Xor carries Xor term) And mask33) >> 2) Or (high << 31)
            carries = ((majority And mask33) >> 1) Or (((Not upper >> 1) And 1UL) << 32)
            upper >>= 2
        Next
        ' Se il moltiplicatore termina in anticipo il barrel shifter espone
        ' il bit 31; dopo quattro iterazioni di MULL espone il bit 63.
        Dim bit = If(iterations = 4, 63, 31) - 1 - 8 * iterations
        Return ((carries >> bit) And 1UL) <> 0
    End Function

    Private Sub SetFlags(res As UInteger, Optional v1 As UInteger = 0, Optional v2 As UInteger = 0, Optional opType As Integer = 0, Optional carryOut As Integer = -1)
        Dim n = (res And &H80000000UI) <> 0 : Dim z = (res = 0)
        Dim c = If(carryOut <> -1, carryOut = 1, (CPSR And &H20000000UI) <> 0)
        Dim v = (CPSR And &H10000000UI) <> 0
        If opType = 1 Then 
            Dim res64 = CULng(v1) + CULng(v2)
            c = (res64 > &HFFFFFFFFUL)
            v = (Not (v1 Xor v2) And (v1 Xor res) And &H80000000UI) <> 0 
        ElseIf opType = 2 Then 
            Dim res64 = CULng(v1) - CULng(v2)
            c = (res64 < &H100000000UL)
            v = ((v1 Xor v2) And (v1 Xor res) And &H80000000UI) <> 0
        End If
        CPSR = (CPSR And &H0FFFFFFFUI) Or If(n, &H80000000UI, 0UI) Or If(z, &H40000000UI, 0UI) Or If(c, &H20000000UI, 0UI) Or If(v, &H10000000UI, 0UI)
    End Sub

    Private Function CheckCondition(cond As UInteger) As Boolean
        Dim n = (CPSR And &H80000000UI) <> 0 : Dim z = (CPSR And &H40000000UI) <> 0
        Dim c = (CPSR And &H20000000UI) <> 0 : Dim v = (CPSR And &H10000000UI) <> 0
        Select Case cond
            Case 0 : Return z 
            Case 1 : Return Not z 
            Case 2 : Return c 
            Case 3 : Return Not c 
            Case 4 : Return n 
            Case 5 : Return Not n 
            Case 6 : Return v 
            Case 7 : Return Not v 
            Case 8 : Return c AndAlso Not z 
            Case 9 : Return Not c OrElse z 
            Case 10 : Return n = v 
            Case 11 : Return n <> v 
            Case 12 : Return Not z AndAlso (n = v) 
            Case 13 : Return z OrElse (n <> v) 
            Case 14 : Return True 
        End Select
        Return True
    End Function
End Class
