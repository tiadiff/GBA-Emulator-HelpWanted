Imports System.Drawing.Drawing2D
Imports System.Drawing.Imaging
Imports System.Runtime.InteropServices

' Entrambi i core, i due ingressi e il cavo vivono sullo stesso thread UI.
' I checkpoint espliciti contengono entrambi i GBA. Nessun accesso ai salvataggi batteria.
Friend NotInheritable Class LocalLinkForm
    Inherits Form

    Private ReadOnly parentCore, childCore As GBACore
    Private ReadOnly cable As GBACore.MultiplayerCable
    Private ReadOnly clock As New System.Windows.Forms.Timer With {.Interval = 16}
    Private ReadOnly parentScreen, childScreen As New LinkScreen()
    Private ReadOnly status As New Label()
    Private parentKeys, childKeys As Integer
    Private ticks As Integer
    Private lastSlot, initialDirectory, suggestedName As String
    Private ReadOnly pauseButton As New ToolStripButton("Pausa (F8)")

    Public Sub New(parentRom As String, childRom As String, bios As String)
        Me.Text = "VB-GBA | Multiplayer locale"
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.ClientSize = New Size(1000, 535)
        Me.MinimumSize = New Size(690, 390)
        Me.KeyPreview = True
        Me.BackColor = Color.FromArgb(21, 27, 36)
        Me.ForeColor = Color.WhiteSmoke
        Me.AutoScaleMode = AutoScaleMode.Dpi

        parentCore = Boot(parentRom, bios)
        childCore = Boot(childRom, bios)
        cable = GBACore.MultiplayerCable.Connect(parentCore, childCore)

        initialDirectory = IO.Path.GetDirectoryName(IO.Path.GetFullPath(parentRom))
        suggestedName = IO.Path.GetFileNameWithoutExtension(parentRom) & "-coppia.gbalink"
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 5, .Padding = New Padding(10, 5, 10, 5)
        }
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, 32))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, 30))
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, 56))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, 30))
        Me.Controls.Add(grid)
        Dim toolbar As New ToolStrip With {
            .GripStyle = ToolStripGripStyle.Hidden, .Dock = DockStyle.Top, .TabStop = False,
            .BackColor = Me.BackColor, .ForeColor = Me.ForeColor
        }
        Dim saveButton As New ToolStripButton("Salva coppia… (F5)")
        Dim loadButton As New ToolStripButton("Apri coppia… (F9)")
        AddHandler saveButton.Click, Sub() ChooseCheckpoint(save:=True)
        AddHandler loadButton.Click, Sub() ChooseCheckpoint(save:=False)
        AddHandler pauseButton.Click, Sub() TogglePause()
        toolbar.Items.AddRange({saveButton, loadButton, New ToolStripSeparator(), pauseButton})
        Me.Controls.Add(toolbar)

        Dim title = Caption("VB-GBA   /   MULTIPLAYER LOCALE     ·     " & If(bios Is Nothing, "HLE", "BIOS"), Color.White)
        grid.Controls.Add(title, 0, 0)
        grid.SetColumnSpan(title, 2)
        Dim blue = Color.FromArgb(117, 214, 244), amber = Color.FromArgb(252, 196, 111)
        grid.Controls.Add(Caption("P1  ·  GENITORE     /     " & IO.Path.GetFileName(parentRom), blue), 0, 1)
        grid.Controls.Add(Caption("P2  ·  FIGLIO     /     " & IO.Path.GetFileName(childRom), amber), 1, 1)
        grid.Controls.Add(parentScreen, 0, 2)
        grid.Controls.Add(childScreen, 1, 2)
        grid.Controls.Add(Caption("Frecce: direzione    Z / X: A / B    C / V: L / R" & vbCrLf & "Invio: Start    Backspace: Select", blue), 0, 3)
        grid.Controls.Add(Caption("WASD: direzione    J / K: A / B    U / I: L / R" & vbCrLf & "P: Start    O: Select", amber), 1, 3)
        status.Dock = DockStyle.Fill
        status.TextAlign = ContentAlignment.MiddleLeft
        status.Text = "In attesa del modo multiplayer delle due cartucce."
        grid.Controls.Add(status, 0, 4)
        grid.SetColumnSpan(status, 2)
        AddHandler clock.Tick, AddressOf AdvancePair
    End Sub

    Private Shared Function Boot(rom As String, bios As String) As GBACore
        Dim core As New GBACore()
        core.APU = New GBACore.GBA_APU(core, playAudio:=False)
        core.LoadTestROM(rom, bios)
        Return core
    End Function

    Private Shared Function Caption(value As String, color As Color) As Label
        Return New Label With {
            .Text = value, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft,
            .AutoEllipsis = True, .ForeColor = color, .UseMnemonic = False
        }
    End Function

    Protected Overrides Sub OnShown(e As EventArgs)
        MyBase.OnShown(e)
        clock.Start()
    End Sub

    Private Sub AdvancePair(sender As Object, e As EventArgs)
        Try
            parentCore.KeyState = CUShort(&H3FF Xor parentKeys)
            childCore.KeyState = CUShort(&H3FF Xor childKeys)
            Dim readyFrames = cable.Advance(280896, draw:=True)
            If (readyFrames And 1) <> 0 Then parentScreen.Present(parentCore.FramePixels)
            If (readyFrames And 2) <> 0 Then childScreen.Present(childCore.FramePixels)
            ticks += 1
            If ticks Mod 15 = 1 Then
                Dim link = If(cable.Ready, "Cavo pronto", "Cavo in attesa")
                status.Text = $"{link}    ·    Scambi completati: {cable.CompletedTransfers:N0}    ·    Audio disattivato; nessun salvataggio batteria."
            End If
        Catch ex As Exception
            clock.Stop()
            status.Text = "Sessione interrotta: " & ex.Message
        End Try
    End Sub

    Private Sub TogglePause()
        If clock.Enabled Then
            clock.Stop()
            pauseButton.Text = "Riprendi (F8)"
            status.Text = $"In pausa    ·    Scambi completati: {cable.CompletedTransfers:N0}"
        Else
            pauseButton.Text = "Pausa (F8)"
            clock.Start()
        End If
    End Sub

    Private Sub ChooseCheckpoint(save As Boolean)
        Dim wasRunning = clock.Enabled
        clock.Stop() ' Anche i timer WinForms possono scattare nel loop di un dialogo modale.
        Try
            Using picker As FileDialog = If(save, DirectCast(New SaveFileDialog With {.OverwritePrompt = True}, FileDialog),
                                            New OpenFileDialog With {.CheckFileExists = True})
                picker.Title = If(save, "Salva entrambi i GBA", "Ripristina entrambi i GBA")
                picker.Filter = "Partita a due VB-GBA (*.gbalink)|*.gbalink"
                picker.DefaultExt = "gbalink"
                picker.RestoreDirectory = True
                picker.InitialDirectory = If(lastSlot Is Nothing, initialDirectory, IO.Path.GetDirectoryName(lastSlot))
                picker.FileName = If(lastSlot IsNot Nothing, IO.Path.GetFileName(lastSlot), If(save, suggestedName, ""))
                If picker.ShowDialog(Me) <> DialogResult.OK Then Return
                Dim path = picker.FileName
                If save Then
                    cable.SavePairState(path)
                Else
                    cable.LoadPairState(path)
                    parentScreen.Present(parentCore.FramePixels)
                    childScreen.Present(childCore.FramePixels)
                End If
                lastSlot = path
                status.Text = If(save, "Coppia salvata: ", "Coppia ripristinata: ") & IO.Path.GetFileName(path) &
                              $"    ·    Scambi: {cable.CompletedTransfers:N0}" & If(wasRunning, "", "    ·    In pausa")
            End Using
        Catch ex As Exception
            MessageBox.Show(Me, ex.Message, "Salvataggio multiplayer", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Finally
            ' Le pressioni fisiche durante il dialogo non vanno consegnate ai giochi.
            parentKeys = 0
            childKeys = 0
            If wasRunning Then clock.Start()
        End Try
    End Sub

    Protected Overrides Function ProcessCmdKey(ByRef msg As Message, keyData As Keys) As Boolean
        If keyData = Keys.F5 OrElse keyData = Keys.F8 OrElse keyData = Keys.F9 Then
            If (msg.LParam.ToInt64() And &H40000000L) = 0 Then
                If keyData = Keys.F8 Then
                    TogglePause()
                Else
                    ChooseCheckpoint(save:=(keyData = Keys.F5))
                End If
            End If
            Return True
        End If
        Return MyBase.ProcessCmdKey(msg, keyData)
    End Function

    Private Shared ReadOnly ParentMap As New Dictionary(Of Keys, Integer) From {
        {Keys.Z, 1}, {Keys.X, 2}, {Keys.Back, 4}, {Keys.Enter, 8},
        {Keys.Right, 16}, {Keys.Left, 32}, {Keys.Up, 64}, {Keys.Down, 128}, {Keys.V, 256}, {Keys.C, 512}
    }
    Private Shared ReadOnly ChildMap As New Dictionary(Of Keys, Integer) From {
        {Keys.J, 1}, {Keys.K, 2}, {Keys.O, 4}, {Keys.P, 8},
        {Keys.D, 16}, {Keys.A, 32}, {Keys.W, 64}, {Keys.S, 128}, {Keys.I, 256}, {Keys.U, 512}
    }

    Protected Overrides Function IsInputKey(keyData As Keys) As Boolean
        Dim code = keyData And Keys.KeyCode
        Return ParentMap.ContainsKey(code) OrElse ChildMap.ContainsKey(code) OrElse MyBase.IsInputKey(keyData)
    End Function

    Private Sub SetKey(e As KeyEventArgs, down As Boolean)
        Dim mask As Integer
        If ParentMap.TryGetValue(e.KeyCode, mask) Then
            parentKeys = If(down, parentKeys Or mask, parentKeys And Not mask)
        ElseIf ChildMap.TryGetValue(e.KeyCode, mask) Then
            childKeys = If(down, childKeys Or mask, childKeys And Not mask)
        Else
            Return
        End If
        e.SuppressKeyPress = True
    End Sub

    Protected Overrides Sub OnKeyDown(e As KeyEventArgs)
        MyBase.OnKeyDown(e)
        SetKey(e, True)
    End Sub

    Protected Overrides Sub OnKeyUp(e As KeyEventArgs)
        MyBase.OnKeyUp(e)
        SetKey(e, False)
    End Sub

    Protected Overrides Sub OnDeactivate(e As EventArgs)
        parentKeys = 0
        childKeys = 0
        MyBase.OnDeactivate(e)
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then
            clock.Dispose()
            If cable IsNot Nothing Then cable.Dispose()
        End If
        MyBase.Dispose(disposing)
    End Sub

    Private NotInheritable Class LinkScreen
        Inherits Control
        Private ReadOnly bitmap As New Bitmap(240, 160, PixelFormat.Format32bppArgb)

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
            If scale >= 1 Then scale = Math.Floor(scale)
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
End Class
