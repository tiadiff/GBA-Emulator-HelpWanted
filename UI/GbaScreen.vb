Imports System.Drawing.Drawing2D
Imports System.Drawing.Imaging
Imports System.Runtime.InteropServices

Friend NotInheritable Class GbaScreen
    Inherits Control
    Private ReadOnly bitmap As New Bitmap(240, 160, PixelFormat.Format32bppArgb)

    Public Property IntegerScale As Boolean = True

    Public Sub New()
        Me.Dock = DockStyle.Fill
        Me.DoubleBuffered = True
        Me.ResizeRedraw = True
        Me.BackColor = Color.Black
        Me.TabStop = False
        SetStyle(ControlStyles.Selectable, False)
    End Sub

    Public Sub Present(pixels() As Integer)
        Dim rect As New Rectangle(0, 0, bitmap.Width, bitmap.Height)
        Dim data = bitmap.LockBits(rect, ImageLockMode.WriteOnly, bitmap.PixelFormat)
        Try
            Marshal.Copy(pixels, 0, data.Scan0, pixels.Length)
        Finally
            bitmap.UnlockBits(data)
        End Try
        Invalidate()
    End Sub

    Protected Overrides Sub OnPaint(e As PaintEventArgs)
        MyBase.OnPaint(e)
        Dim scale = Math.Min(ClientSize.Width / bitmap.Width, ClientSize.Height / bitmap.Height)
        If IntegerScale AndAlso scale >= 1 Then scale = Math.Floor(scale)
        Dim w = CInt(bitmap.Width * scale), h = CInt(bitmap.Height * scale)
        If w < 1 OrElse h < 1 Then Return
        Dim dest As New Rectangle((ClientSize.Width - w) \ 2, (ClientSize.Height - h) \ 2, w, h)
        e.Graphics.InterpolationMode = InterpolationMode.NearestNeighbor
        e.Graphics.PixelOffsetMode = PixelOffsetMode.Half
        e.Graphics.DrawImage(bitmap, dest, 0, 0, bitmap.Width, bitmap.Height, GraphicsUnit.Pixel)
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then bitmap.Dispose()
        MyBase.Dispose(disposing)
    End Sub
End Class
