Imports System.IO

Partial Public Class GBACore
    ' Il renderer differito conserva un solo stato di base per riga. Ogni cambio
    ' effettivo aggiunge un confine: al massimo 239 e mai due sullo stesso dot.
    Private Structure BlendChange
        Public X As Byte
        Public Packed As UInteger
    End Structure
    Private ReadOnly blendCounts(159) As Byte
    Private ReadOnly blendChanges(159)() As BlendChange

    Private Shared Function PackBlend(ctrl As UShort, alpha As UShort, fade As UShort) As UInteger
        Dim eva = CUInt(Math.Min(16, CInt(alpha) And 31))
        Dim evb = CUInt(Math.Min(16, (CInt(alpha) >> 8) And 31))
        Dim evy = CUInt(Math.Min(16, CInt(fade) And 31))
        Return CUInt(ctrl And &H3FFFUS) Or (eva << 14) Or (evb << 19) Or (evy << 24)
    End Function

    Private Function BaselineBlend(y As Integer) As UInteger
        Return PackBlend(blendControl(y), blendAlpha(y), blendY(y))
    End Function

    Private Sub ReserveBlendChanges(y As Integer, count As Integer)
        Dim old = blendChanges(y)
        If old IsNot Nothing AndAlso old.Length >= count Then Return
        Dim capacity = Math.Min(239, Math.Max(count, If(old Is Nothing, 4, old.Length * 2)))
        Array.Resize(blendChanges(y), capacity)
    End Sub

    Private Sub UpdateBlendRaster()
        Dim y = InternalVCount
        If y >= 160 Then Return
        ' La prima lettura del pixel riguarda i layer; mode/target e coefficienti
        ' vengono usati dal mixer nella stessa fase del gate SFX della finestra.
        Dim x = PastDots(CycleCount, WindowFxPhase, 240)
        If x = 240 Then Return
        If x = 0 Then
            LatchBlend(y)
            Return
        End If
        Dim n = CInt(blendCounts(y)), changes = blendChanges(y)
        Dim nextValue = PackBlend(ReadIO16(&H50), ReadIO16(&H52), ReadIO16(&H54))
        Dim last = If(n = 0, BaselineBlend(y), changes(n - 1).Packed)
        If nextValue = last Then Return
        If n > 0 AndAlso changes(n - 1).X = x Then
            Dim previous = If(n = 1, BaselineBlend(y), changes(n - 2).Packed)
            If nextValue = previous Then
                blendCounts(y) = CByte(n - 1)
            Else
                changes(n - 1).Packed = nextValue
            End If
        Else
            ReserveBlendChanges(y, n + 1)
            blendChanges(y)(n) = New BlendChange With {.X = CByte(x), .Packed = nextValue}
            blendCounts(y) = CByte(n + 1)
        End If
    End Sub

    Private Function RequiresBlendSlot() As Boolean
        Return blendCounts.Any(Function(n) n <> 0)
    End Function

    Private Sub TransferBlendRaster(state As StateStream)
        state.Tag(&H31584642UI) ' BFX1
        state.Block(blendCounts)
        For y = 0 To 159
            Dim n = CInt(blendCounts(y))
            If n > 239 Then Throw New InvalidDataException("Troppi cambi colore sulla riga.")
            If n = 0 Then Continue For
            If state.Reading Then ReserveBlendChanges(y, n)
            Dim previousX As Integer = 0, previousValue = BaselineBlend(y)
            For i = 0 To n - 1
                Dim change = blendChanges(y)(i)
                state.Field(change.X)
                state.Field(change.Packed)
                Dim p = change.Packed
                If change.X <= previousX OrElse change.X >= 240 OrElse p = previousValue OrElse
                    (p >> 24) > 16UI OrElse ((p >> 19) And 31UI) > 16UI OrElse ((p >> 14) And 31UI) > 16UI Then
                    Throw New InvalidDataException("Transizione colore non valida nello stato.")
                End If
                If state.Reading Then blendChanges(y)(i) = change
                previousX = change.X
                previousValue = p
            Next
        Next
    End Sub

    Private Shared Function Blend555(a As Integer, b As Integer, eva As Integer, evb As Integer) As Integer
        Dim r = Math.Min(31, (((a And 31) * eva) + ((b And 31) * evb)) >> 4)
        Dim g = Math.Min(31, ((((a >> 5) And 31) * eva) + (((b >> 5) And 31) * evb)) >> 4)
        Dim blue = Math.Min(31, ((((a >> 10) And 31) * eva) + (((b >> 10) And 31) * evb)) >> 4)
        Return r Or (g << 5) Or (blue << 10)
    End Function

    Private Shared Function Fade555(color As Integer, evy As Integer, lighten As Boolean) As Integer
        Dim distance = If(lighten, color Xor &H7FFF, color)
        Dim dr = ((distance And 31) * evy) >> 4
        Dim dg = (((distance >> 5) And 31) * evy) >> 4
        Dim db = ((distance >> 10) * evy) >> 4
        Dim delta = dr Or (dg << 5) Or (db << 10)
        Return If(lighten, color + delta, color - delta)
    End Function

    Private Sub ResolveLineColors(y As Integer)
        Dim packed = BaselineBlend(y)
        Dim row = 240 * y, firstPixel = row
        Dim changes = blendChanges(y)
        For i = 0 To CInt(blendCounts(y)) - 1
            Dim split = row + CInt(changes(i).X)
            ResolveColorSpan(firstPixel, split, packed)
            packed = changes(i).Packed
            firstPixel = split
        Next
        ResolveColorSpan(firstPixel, row + 240, packed)
    End Sub

    Private Sub ResolveColorSpan(start As Integer, limit As Integer, packed As UInteger)
        Dim ctrl = CInt(packed And &H3FFFUI)
        Dim mode = (ctrl >> 6) And 3, first = ctrl And 63, second = (ctrl >> 8) And 63
        Dim eva = CInt((packed >> 14) And 31UI), evb = CInt((packed >> 19) And 31UI)
        Dim evy = CInt(packed >> 24)
        For pos = start To limit - 1
            Dim top = frontPixels(pos)
            Dim color = top And &H7FFF
            If ctrl <> 0 Then
                Dim layer = top >> 16
                Dim lower = behindPixels(pos)
                Dim secondVisible = ((lower >> 16) And second) <> 0
                ' L'alpha forzato di un OBJ semitrasparente precede il permesso
                ' SFX della finestra. Occorre comunque il secondo target visibile.
                If (layer And SemiTransparent) <> 0 AndAlso secondVisible Then
                    color = Blend555(color, lower, eva, evb)
                ElseIf (WinMaskCache(pos) And 32) <> 0 AndAlso (layer And first) <> 0 Then
                    If mode = 1 AndAlso secondVisible Then
                        color = Blend555(color, lower, eva, evb)
                    ElseIf mode >= 2 Then
                        color = Fade555(color, evy, mode = 2)
                    End If
                End If
            End If
            ' Espansione RGB ed eventuale correzione cromatica solo dopo il mixer.
            FramePixels(pos) = GBAtoARGB(CUShort(color))
        Next
    End Sub

End Class
