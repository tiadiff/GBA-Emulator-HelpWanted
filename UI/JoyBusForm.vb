Imports System.Buffers.Binary
Imports System.Diagnostics
Imports System.Globalization

' The guest, its buttons and every host command share this window's UI thread.
' Nothing is connected to a console, COM port or network socket.
Friend NotInheritable Class JoyBusForm
    Inherits Form

    Private Const FrameClocks As Integer = 280896
    Private Const FrameSeconds As Double = FrameClocks / 16777216.0
    Private ReadOnly core As GBACore
    Private ReadOnly host As GBACore.JoyBusHost
    Private ReadOnly clock As New System.Windows.Forms.Timer With {.Interval = 10}
    Private ReadOnly lcd As New GbaScreen()
    Private ReadOnly wordBox As New TextBox With {.Text = "12345678", .MaxLength = 10, .Dock = DockStyle.Fill, .AccessibleName = "Parola esadecimale"}
    Private ReadOnly log As New ListBox With {.Dock = DockStyle.Fill, .HorizontalScrollbar = True, .TabStop = False, .AccessibleName = "Registro comandi JoyBus"}
    Private ReadOnly stateLine As New Label()
    Private ReadOnly lastReply As New Label()
    Private ReadOnly pause As New ToolStripButton("Pausa (F8)")
    Private ReadOnly romPath As String
    Private held, pulse, pulseFrames As Integer
    Private lastTick As Long, frameDebt As Double
    Private lastPath As String
    Private ReadOnly foregroundColor As Color = Color.FromArgb(230, 237, 244)
    Private ReadOnly accent As Color = Color.FromArgb(130, 214, 238)

    Public Sub New(rom As String, bios As String)
        Text = "VB-GBA | Host JoyBus locale"
        ClientSize = New Size(980, 470)
        MinimumSize = New Size(720, 440)
        StartPosition = FormStartPosition.CenterScreen
        KeyPreview = True
        AutoScaleMode = AutoScaleMode.Dpi
        BackColor = Color.FromArgb(21, 27, 36)
        ForeColor = foregroundColor
        romPath = IO.Path.GetFullPath(rom)
        core = New GBACore()
        core.APU = New GBACore.GBA_APU(core, playAudio:=False)
        core.LoadTestROM(romPath, bios)
        host = GBACore.JoyBusHost.Connect(core)

        Dim grid As New TableLayoutPanel With {
            .ColumnCount = 2, .RowCount = 3, .Dock = DockStyle.Fill, .Padding = New Padding(10, 5, 10, 5)
        }
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 53))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 47))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, 32))
        grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, 37))
        Controls.Add(grid)
        grid.Controls.Add(Caption("GBA   /   " & IO.Path.GetFileName(rom) & "    ·    " & If(bios Is Nothing, "HLE", "BIOS"), accent), 0, 0)
        grid.Controls.Add(Caption("HOST JOYBUS   /   COMANDI LOCALI", Color.FromArgb(252, 196, 111)), 1, 0)
        grid.Controls.Add(lcd, 0, 1)
        grid.Controls.Add(Caption("GBA:  Z = A     X = B     L = L     ·     Audio disattivato", accent), 0, 2)

        Dim panel As New TableLayoutPanel With {.ColumnCount = 1, .RowCount = 7, .Dock = DockStyle.Fill, .Padding = New Padding(5, 0, 0, 0)}
        panel.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        For Each rowHeight As Integer In {24, 32, 35, 35, 34, 23}
            panel.RowStyles.Add(New RowStyle(SizeType.Absolute, rowHeight))
        Next
        panel.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        grid.Controls.Add(panel, 1, 1)
        panel.Controls.Add(Caption("Parola da inviare al GBA (esadecimale, 1–8 cifre)", foregroundColor), 0, 0)
        panel.Controls.Add(wordBox, 0, 1)
        Dim dataRow = ButtonRow(New String() {"Invia (15)", "Leggi (14)"}, New Action() {Sub() Command(&H15), Sub() Command(&H14)})
        Dim controlRow = ButtonRow(New String() {"Stato (00)", "Reset bus (FF)"}, New Action() {Sub() Command(0), Sub() Command(&HFF)})
        panel.Controls.Add(dataRow, 0, 2)
        panel.Controls.Add(controlRow, 0, 3)
        ConfigureLabel(lastReply, accent)
        lastReply.Text = "Nessun comando inviato."
        lastReply.AccessibleName = "Ultima risposta JoyBus"
        panel.Controls.Add(lastReply, 0, 4)
        panel.Controls.Add(Caption("Richiesta  →  risposta    /    byte in ordine di trasmissione", foregroundColor), 0, 5)
        log.BackColor = Color.FromArgb(28, 34, 45)
        log.ForeColor = foregroundColor
        panel.Controls.Add(log, 0, 6)
        ConfigureLabel(stateLine, foregroundColor)
        stateLine.AccessibleName = "Registri JoyBus"
        grid.Controls.Add(stateLine, 1, 2)

        Dim toolbar As New ToolStrip With {
            .Dock = DockStyle.Top, .GripStyle = ToolStripGripStyle.Hidden, .TabStop = False,
            .BackColor = BackColor, .ForeColor = foregroundColor
        }
        Dim save As New ToolStripButton("Salva stato… (F5)")
        Dim load As New ToolStripButton("Apri stato… (F9)")
        AddHandler save.Click, Sub() Slot(True)
        AddHandler load.Click, Sub() Slot(False)
        AddHandler pause.Click, Sub() TogglePause()
        toolbar.Items.AddRange({save, load, pause, New ToolStripSeparator()})
        For Each entry In New (Title As String, Mask As Integer)() {("GBA A", 1), ("GBA B", 2), ("GBA L", 512)}
            Dim mask = entry.Mask
            Dim key As New ToolStripButton(entry.Title)
            AddHandler key.Click, Sub() PressGuest(mask)
            toolbar.Items.Add(key)
        Next
        Controls.Add(toolbar)
        AddHandler wordBox.Enter, Sub() held = 0
        AddHandler clock.Tick, AddressOf AdvanceGuest
        RefreshRegisters()
    End Sub

    Private Shared Sub ConfigureLabel(label As Label, ink As Color)
        label.Dock = DockStyle.Fill
        label.TextAlign = ContentAlignment.MiddleLeft
        label.ForeColor = ink
        label.AutoEllipsis = True
        label.UseMnemonic = False
    End Sub

    Private Shared Function Caption(value As String, ink As Color) As Label
        Dim label As New Label With {.Text = value}
        ConfigureLabel(label, ink)
        Return label
    End Function

    Private Shared Function ButtonRow(titles As String(), actions As Action()) As TableLayoutPanel
        Dim row As New TableLayoutPanel With {.ColumnCount = 2, .RowCount = 1, .Dock = DockStyle.Fill, .Margin = Padding.Empty}
        For i = 0 To 1
            row.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
            Dim act = actions(i)
            Dim item As New Button With {.Text = titles(i), .Dock = DockStyle.Fill, .UseVisualStyleBackColor = True, .ForeColor = SystemColors.ControlText}
            AddHandler item.Click, Sub() act()
            row.Controls.Add(item, i, 0)
        Next
        Return row
    End Function

    Private Sub RefreshRegisters()
        Dim ready = If(host.Ready, "Pronto", If(core.IsStopped, "STOP", "In attesa di RCNT"))
        stateLine.Text = $"{ready}    ·    JOYCNT {core.Peek16(&H4000140UI):X4}    JOYSTAT {core.Peek16(&H4000158UI):X2}"
    End Sub

    Private Shared Function HexBytes(data As Byte()) As String
        Return BitConverter.ToString(data).Replace("-", " ")
    End Function

    Private Sub Note(line As String)
        If log.Items.Count >= 32 Then log.Items.RemoveAt(0)
        log.Items.Add(line)
        log.TopIndex = log.Items.Count - 1
    End Sub

    Private Sub Command(op As Byte)
        Dim packet As Byte() = {op}
        Dim word As UInteger
        If op = &H15 Then
            Dim raw = wordBox.Text.Trim()
            If raw.StartsWith("0x", StringComparison.OrdinalIgnoreCase) Then raw = raw.Substring(2)
            If raw.Length < 1 OrElse raw.Length > 8 OrElse Not UInteger.TryParse(raw, NumberStyles.AllowHexSpecifier, CultureInfo.InvariantCulture, word) Then
                lastReply.Text = "Inserisci da 1 a 8 cifre esadecimali. Comando non inviato."
                Return
            End If
            packet = New Byte(4) {}
            packet(0) = op
            BinaryPrimitives.WriteUInt32LittleEndian(packet.AsSpan(1), word)
        End If
        Dim reply = host.Exchange(packet)
        Select Case reply.Length
            Case 0 : lastReply.Text = "Nessuna risposta: il GBA non è in modalità JoyBus attiva."
            Case 1 : lastReply.Text = $"Host → GBA: 0x{word:X8}    ({word})"
            Case 3 : lastReply.Text = $"Tipo GBA: {reply(0):X2} {reply(1):X2}    ·    stato {reply(2):X2}"
            Case 5
                Dim value = BinaryPrimitives.ReadUInt32LittleEndian(reply.AsSpan(0, 4))
                lastReply.Text = $"GBA → host: 0x{value:X8}    ({value})"
        End Select
        Note($"{HexBytes(packet)}    →    {If(reply.Length = 0, "—", HexBytes(reply))}")
        RefreshRegisters()
    End Sub

    Protected Overrides Sub OnShown(e As EventArgs)
        MyBase.OnShown(e)
        pause.Owner.Focus()
        ResumeClock()
    End Sub

    Private Sub ResumeClock()
        lastTick = Stopwatch.GetTimestamp()
        frameDebt = 0
        pause.Text = "Pausa (F8)"
        clock.Start()
    End Sub

    Private Sub ReleaseKeys()
        held = 0
        pulse = 0
        pulseFrames = 0
    End Sub

    Private Sub TogglePause()
        If clock.Enabled Then
            clock.Stop()
            ReleaseKeys()
            pause.Text = "Riprendi (F8)"
        Else
            ResumeClock()
        End If
    End Sub

    Private Sub PressGuest(mask As Integer)
        If Not clock.Enabled Then Return
        pulse = mask
        pulseFrames = 3
    End Sub

    Private Sub AdvanceGuest(sender As Object, e As EventArgs)
        Try
            Dim now = Stopwatch.GetTimestamp()
            frameDebt = Math.Min(3 * FrameSeconds, frameDebt + (now - lastTick) / CDbl(Stopwatch.Frequency))
            lastTick = now
            Dim redraw = False
            While frameDebt >= FrameSeconds
                core.KeyState = CUShort(&H3FF Xor (held Or pulse))
                Dim limit = core.TotalCycles + FrameClocks
                While core.TotalCycles < limit
                    If Not core.IsRunning OrElse core.DebuggerPaused Then Throw New InvalidOperationException("CPU non in esecuzione.")
                    If core.IsStopped AndAlso Not core.StopWakePending Then Exit While
                    If core.StepCycle(True, CInt(limit - core.TotalCycles)) Then
                        core.RenderFrame()
                        redraw = True
                    End If
                End While
                If pulseFrames > 0 Then
                    pulseFrames -= 1
                    If pulseFrames = 0 Then pulse = 0
                End If
                frameDebt -= FrameSeconds
            End While
            If redraw Then lcd.Present(core.FramePixels)
            RefreshRegisters()
        Catch ex As Exception
            clock.Stop()
            ReleaseKeys()
            lastReply.Text = "Sessione interrotta: " & ex.Message
        End Try
    End Sub

    Private Sub Slot(save As Boolean)
        Dim wasRunning = clock.Enabled
        clock.Stop()
        ReleaseKeys()
        Try
            Using picker As FileDialog = If(save, DirectCast(New SaveFileDialog With {.OverwritePrompt = True}, FileDialog),
                                            New OpenFileDialog With {.CheckFileExists = True})
                picker.Title = If(save, "Salva stato JoyBus", "Ripristina stato JoyBus")
                picker.Filter = "Stato GBA JoyBus (*.gbajoy)|*.gbajoy"
                picker.DefaultExt = "gbajoy"
                picker.RestoreDirectory = True
                picker.InitialDirectory = IO.Path.GetDirectoryName(If(lastPath, romPath))
                picker.FileName = If(lastPath IsNot Nothing, IO.Path.GetFileName(lastPath),
                                     If(save, IO.Path.GetFileNameWithoutExtension(romPath) & "-joybus.gbajoy", ""))
                If picker.ShowDialog(Me) <> DialogResult.OK Then Return
                If save Then
                    If Not String.Equals(IO.Path.GetExtension(picker.FileName), ".gbajoy", StringComparison.OrdinalIgnoreCase) Then
                        Throw New ArgumentException("Usare l'estensione .gbajoy per questo stato diagnostico.")
                    End If
                    core.SaveState(picker.FileName)
                Else
                    core.LoadState(picker.FileName)
                    If Not core.IsStopped Then core.RenderFrame()
                    lcd.Present(core.FramePixels)
                    log.Items.Clear() ' The host log is not guest state. Never replay old commands.
                End If
                lastPath = picker.FileName
                lastReply.Text = If(save, "Stato salvato: ", "Stato ripristinato: ") & IO.Path.GetFileName(lastPath)
                RefreshRegisters()
            End Using
        Catch ex As Exception
            MessageBox.Show(Me, ex.Message, "Stato JoyBus", MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Finally
            If wasRunning Then ResumeClock()
        End Try
    End Sub

    Protected Overrides Function ProcessCmdKey(ByRef msg As Message, keyData As Keys) As Boolean
        If keyData = Keys.F5 OrElse keyData = Keys.F8 OrElse keyData = Keys.F9 Then
            If (msg.LParam.ToInt64() And &H40000000L) = 0 Then
                If keyData = Keys.F8 Then
                    TogglePause()
                Else
                    Slot(keyData = Keys.F5)
                End If
            End If
            Return True
        End If
        Return MyBase.ProcessCmdKey(msg, keyData)
    End Function

    Private Sub GuestKey(e As KeyEventArgs, down As Boolean)
        If Not clock.Enabled OrElse wordBox.Focused OrElse e.Modifiers <> Keys.None Then Return
        Dim mask As Integer
        Select Case e.KeyCode
            Case Keys.Z : mask = 1
            Case Keys.X : mask = 2
            Case Keys.L : mask = 512
            Case Else : Return
        End Select
        held = If(down, held Or mask, held And Not mask)
        e.SuppressKeyPress = True
    End Sub

    Protected Overrides Sub OnKeyDown(e As KeyEventArgs)
        MyBase.OnKeyDown(e)
        GuestKey(e, True)
    End Sub

    Protected Overrides Sub OnKeyUp(e As KeyEventArgs)
        MyBase.OnKeyUp(e)
        GuestKey(e, False)
    End Sub

    Protected Overrides Sub OnDeactivate(e As EventArgs)
        ReleaseKeys()
        MyBase.OnDeactivate(e)
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then
            clock.Dispose()
            host?.Dispose()
        End If
        MyBase.Dispose(disposing)
    End Sub
End Class
