Partial Public Class GBACore
    ' SWI matematiche. Tempi al netto del fetch SWI, della lettura del numero
    ' del servizio e del refill del chiamante (gestiti in HandleSWI/StepCycle).
    ' I costi variabili seguono gli operandi, non il programma chiamante.
    Private Shared Function QuotientClocks(n As UInteger, d As UInteger, q As UInteger) As Integer
        If d = 0 Then Return 0
        ' Normalizzazione del divisore e produzione di un bit per iterazione.
        Dim clocks = 8 * System.Numerics.BitOperations.Log2(q)
        While d < (n >> 1)
            d <<= 1
            clocks += 5
        End While
        Return clocks
    End Function

    Private Shared Function SignedQuotient(n As Integer, d As Integer, ByRef clocks As Integer) As Integer
        ' Allargare prima della divisione: anche INT_MIN / -1 deve tornare a 32 bit.
        If d = 0 Then Return If(n < 0, -1, 1)
        Dim q As Long = CLng(n) \ CLng(d)
        clocks += QuotientClocks(CUInt(Math.Abs(CLng(n))), CUInt(Math.Abs(CLng(d))), CUInt(Math.Abs(q)))
        Return CInt(q)
    End Function

    Private Sub BiosDiv(swap As Boolean)
        Dim n = CInt(R(If(swap, 1, 0)))
        Dim d = CInt(R(If(swap, 0, 1)))
        Dim clocks = If(swap, 69, 66)
        Dim q = SignedQuotient(n, d, clocks)
        R(0) = CUInt(q)
        R(1) = CUInt(n - q * d)
        R(3) = CUInt(Math.Abs(CLng(q)))
        AdvanceHardware(clocks)
    End Sub

    Private Sub BiosSqrt()
        ' Newton intero, partendo dalla potenza di due subito sopra la radice.
        ' Anche il quoziente e la media finali restano visibili al chiamante.
        Dim n = R(0)
        Dim upper = n
        Dim root = 1UI
        Dim clocks = 57
        While upper > root
            upper >>= 1
            root <<= 1
            clocks += 6
        End While
        Do
            Dim q = If(root = 0, 1UI, n \ root)
            Dim mean = (root + q) >> 1
            clocks += 19 + QuotientClocks(n, root, q)
            If mean >= root Then
                R(0) = root
                R(1) = mean
                R(3) = q
                Exit Do
            End If
            root = mean
        Loop
        AdvanceHardware(clocks)
    End Sub

    ' Polinomio Q14 documentato per ArcTan (GBA BIOS Reference, SWI 09h).
    ' MUL conserva i 32 bit bassi; gli shift a destra sono aritmetici.
    Private Shared ReadOnly AtanTerms As Integer() = {&H390, &H91C, &HFB6, &H16AA, &H2081, &H3651, &HA2F9}

    Private Function FixedAtan(x As Integer, ByRef clocks As Integer) As Integer
        Dim t As Integer = -((x * x) >> 14)
        Dim acc = &HA9
        clocks += 80 + 2 * MultiplyIterations(CUInt(x))
        For Each term In AtanTerms
            clocks += MultiplyIterations(CUInt(acc))
            acc = term + ((acc * t) >> 14)
        Next
        R(1) = CUInt(t)
        R(3) = CUInt(acc)
        Return (acc * x) >> 16
    End Function

    Private Sub BiosAtan2()
        Dim x = CInt(R(0))
        Dim y = CInt(R(1))
        Dim angle, clocks As Integer
        If y = 0 Then
            angle = If(x < 0, &H8000, 0)
            clocks = If(x < 0, 73, 70)
        ElseIf x = 0 Then
            angle = If(y < 0, &HC000, &H4000)
            clocks = If(y < 0, 77, 75)
        Else
            ' A parità di modulo viene privilegiato X, tranne nel terzo quadrante.
            Dim ax = Math.Abs(CLng(x))
            Dim ay = Math.Abs(CLng(y))
            Dim alongX = ax > ay OrElse (ax = ay AndAlso (x > 0 OrElse y > 0))
            Dim n = If(alongX, y, x) << 14
            Dim d = If(alongX, x, y)
            If y > 0 Then
                clocks = If(x > 0, If(alongX, 84, 86), If(alongX, 87, 88))
            Else
                clocks = If(x > 0, If(alongX, 87, 91), If(alongX, 89, 87))
            End If
            Dim ratio = SignedQuotient(n, d, clocks)
            Dim a = FixedAtan(ratio, clocks)
            If alongX Then
                angle = If(x < 0, &H8000, If(y < 0, &H10000, 0)) + a
            Else
                angle = If(y < 0, &HC000, &H4000) - a
            End If
        End If
        R(0) = CUInt(angle)
        R(3) = &H170UI
        AdvanceHardware(clocks)
    End Sub
End Class
