Imports System.Drawing
Imports System.Runtime.InteropServices

Partial Public Class GBACore
    ' Intervallo semiaperto: con estremi invertiti sono visibili entrambe
    ' le estremità dello schermo, non solo la parte dopo il limite iniziale.
    Private Shared Function InWindow(coordinate As Integer, limits As UShort) As Boolean
        Dim first As Integer = limits >> 8
        Dim last As Integer = limits And 255
        If first > last Then Return coordinate >= first OrElse coordinate < last
        Return coordinate >= first AndAlso coordinate < last
    End Function

    Private Sub BuildWindowMask()
        For y = 0 To 159
            Dim dispCnt = DISPCNT_Line(y)
            Dim win0Enabled = (dispCnt And &H2000) <> 0
            Dim win1Enabled = (dispCnt And &H4000) <> 0
            Dim objWinEnabled = (dispCnt And &H8000) <> 0 AndAlso (dispCnt And &H1000) <> 0

            If Not win0Enabled AndAlso Not win1Enabled AndAlso Not objWinEnabled Then
                For x = 0 To 239 : WinMaskCache(y * 240 + x) = &H3F : Next
                Continue For
            End If

            Dim winIn = WININ_Line(y)
            Dim winOut = WINOUT_Line(y)

            Dim w0Mask = CByte(winIn And &H3F)
            Dim w1Mask = CByte((winIn >> 8) And &H3F)
            Dim outMask = CByte(winOut And &H3F)
            Dim objWMask = CByte((winOut >> 8) And &H3F)

            Dim w0_active_y = win0Enabled AndAlso InWindow(y, WIN0V_Line(y))
            Dim w1_active_y = win1Enabled AndAlso InWindow(y, WIN1V_Line(y))

            For x = 0 To 239
                Dim i = y * 240 + x
                If w0_active_y AndAlso InWindow(x, WIN0H_Line(y)) Then
                    WinMaskCache(i) = w0Mask
                ElseIf w1_active_y AndAlso InWindow(x, WIN1H_Line(y)) Then
                    WinMaskCache(i) = w1Mask
                ElseIf objWinEnabled AndAlso ObjWinPixelsCache(i) Then
                    WinMaskCache(i) = objWMask
                Else
                    WinMaskCache(i) = outMask
                End If
            Next
        Next
    End Sub

End Class
