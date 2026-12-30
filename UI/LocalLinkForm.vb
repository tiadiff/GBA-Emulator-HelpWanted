Imports System.Diagnostics
Imports Seat = WinFormsApp1.LocalPlayerInput.Seat
Imports NAudio.Wave
Imports System.Drawing.Drawing2D
Imports System.Drawing.Imaging
Imports System.Runtime.InteropServices

' Entrambi i core, i due ingressi e il cavo vivono sullo stesso thread UI.
' I checkpoint espliciti contengono entrambi i GBA. Nessun accesso ai salvataggi batteria.
Friend NotInheritable Class LocalLinkForm
    Inherits Form

    Private ReadOnly parentCore, childCore As GBACore
    Private ReadOnly cable As GBACore.MultiplayerCable
    Private ReadOnly clock As New System.Windows.Forms.Timer With {.Interval = 8}
    Private Const FrameClocks As Integer = 280896
    Private Const FrameSeconds As Double = FrameClocks / 16777216.0
    Private lastTick As Long
    Private frameDebt As Double
    Private ReadOnly monitor As LocalLinkAudio
    Private speaker As WaveOutEvent
    Private outputStarted As Boolean
    Private listener As LocalLinkAudio.Source
    Private ReadOnly audioButton As New ToolStripDropDownButton()
    Private audioNotice As String = ""
    Private ReadOnly parentScreen, childScreen As New LinkScreen()
    Private ReadOnly status As New Label()
    Private ReadOnly playerInput As New LocalPlayerInput(New WindowsGamepads())
    Private ReadOnly controllerMenu As New ToolStripDropDownButton("Controller")
    Private ReadOnly seatMenus As ToolStripMenuItem() = {New ToolStripMenuItem("P1 · Genitore"), New ToolStripMenuItem("P2 · Figlio")}
    Private ReadOnly seatLabels(1) As Label
    Private ReadOnly romNames(1) As String
    Private ReadOnly shownSlots As Integer() = {-2, -2}
    Private ReadOnly shownStates(1) As LocalPlayerInput.PadStatus
    Private windowActive, inputPopup As Boolean
    Private ticks As Integer
    Private lastSlot, initialDirectory, suggestedName As String
    Private ReadOnly pauseButton As New ToolStripButton("Pausa (F8)")

    Public Sub New(parentRom As String, childRom As String, bios As String, kind As GBACore.LocalCableKind)
        Dim titleName As String
        Select Case kind
            Case GBACore.LocalCableKind.Multiplayer : titleName = "Multiplayer locale"
            Case GBACore.LocalCableKind.NormalSerial : titleName = "Seriale normale"
            Case GBACore.LocalCableKind.Uart : titleName = "UART locale"
            Case Else : Throw New ArgumentOutOfRangeException(NameOf(kind))
        End Select
        Me.Text = "VB-GBA | " & titleName
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.ClientSize = New Size(1000, 535)
        Me.MinimumSize = New Size(690, 390)
        Me.KeyPreview = True
        Me.BackColor = Color.FromArgb(21, 27, 36)
        Me.ForeColor = Color.WhiteSmoke
        Me.AutoScaleMode = AutoScaleMode.Dpi

        parentCore = Boot(parentRom, bios)
        childCore = Boot(childRom, bios)
        Select Case kind
            Case GBACore.LocalCableKind.NormalSerial : cable = GBACore.MultiplayerCable.ConnectNormal(parentCore, childCore)
            Case GBACore.LocalCableKind.Uart : cable = GBACore.MultiplayerCable.ConnectUart(parentCore, childCore)
            Case Else : cable = GBACore.MultiplayerCable.Connect(parentCore, childCore)
        End Select
        If kind <> GBACore.LocalCableKind.Multiplayer Then
            seatMenus(0).Text = "P1 · Unità 1"
            seatMenus(1).Text = "P2 · Unità 2"
        End If
        monitor = cable.OpenAudioMonitor()
        listener = If(ConfigManager.CurrentConfig.EnableAudio, LocalLinkAudio.Source.Both, LocalLinkAudio.Source.Muted)

        romNames(0) = IO.Path.GetFileName(parentRom)
        romNames(1) = IO.Path.GetFileName(childRom)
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
        For Each value In [Enum].GetValues(Of LocalLinkAudio.Source)()
            Dim choice = value
            Dim item As New ToolStripMenuItem(SourceName(choice)) With {.Tag = choice}
            AddHandler item.Click, Sub() SetListener(choice)
            audioButton.DropDownItems.Add(item)
        Next
        audioButton.ToolTipText = "Uscita stereo locale · F6 cambia ascolto"
        UpdateAudioMenu()
        BuildControllerMenu()
        For Each menu In {controllerMenu, audioButton}
            AddHandler menu.DropDownOpened, Sub() SetInputPopup(True)
            AddHandler menu.DropDownClosed, Sub() SetInputPopup(False)
        Next
        toolbar.Items.AddRange({saveButton, loadButton, New ToolStripSeparator(), pauseButton,
                               New ToolStripSeparator(), audioButton, controllerMenu})
        Me.Controls.Add(toolbar)

        Dim modeName = If(kind = GBACore.LocalCableKind.NormalSerial, "SERIALE NORMALE 8/32 BIT", titleName.ToUpperInvariant())
        Dim title = Caption("VB-GBA   /   " & modeName & "     ·     " & If(bios Is Nothing, "HLE", "BIOS"), Color.White)
        grid.Controls.Add(title, 0, 0)
        grid.SetColumnSpan(title, 2)
        Dim blue = Color.FromArgb(117, 214, 244), amber = Color.FromArgb(252, 196, 111)
        seatLabels(0) = Caption("", blue)
        seatLabels(1) = Caption("", amber)
        grid.Controls.Add(seatLabels(0), 0, 1)
        grid.Controls.Add(seatLabels(1), 1, 1)
        ShowAssignments()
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

    Private Sub BuildControllerMenu()
        controllerMenu.ToolTipText = "Assegna i controller XInput · F7 scambia solo i pad"
        AddHandler controllerMenu.DropDownOpening, Sub() RefreshControllerList()
        For Each player In {Seat.Parent, Seat.Child}
            Dim current = player
            Dim menu = seatMenus(CInt(current))
            For slot = LocalPlayerInput.NoPad To 3
                Dim selected = slot
                Dim item As New ToolStripMenuItem(If(slot < 0, "Solo tastiera", $"Pad {slot + 1}")) With {.Tag = slot}
                AddHandler item.Click, Sub()
                                           playerInput.Assign(current, selected)
                                           ShowAssignments()
                                       End Sub
                menu.DropDownItems.Add(item)
            Next
            controllerMenu.DropDownItems.Add(menu)
        Next
        Dim swap As New ToolStripMenuItem("Scambia i pad (F7)")
        AddHandler swap.Click, Sub() SwapControllers()
        controllerMenu.DropDownItems.Add(New ToolStripSeparator())
        controllerMenu.DropDownItems.Add(swap)
    End Sub

    Private Sub RefreshControllerList()
        Dim connected = playerInput.InspectSlots()
        For Each menu In seatMenus
            For Each item As ToolStripMenuItem In menu.DropDownItems
                Dim slot = CInt(item.Tag)
                If slot >= 0 Then item.Text = $"Pad {slot + 1} · " & If(connected(slot), "collegato", "assente")
            Next
        Next
    End Sub

    Private Sub SwapControllers()
        playerInput.SwapPads()
        ShowAssignments()
    End Sub

    Private Sub ShowAssignments()
        For Each player In {Seat.Parent, Seat.Child}
            Dim i = CInt(player), slot = playerInput.SlotFor(player), state = playerInput.StatusFor(player)
            If seatLabels(i) Is Nothing OrElse (slot = shownSlots(i) AndAlso state = shownStates(i)) Then Continue For
            shownSlots(i) = slot
            shownStates(i) = state
            Dim hint As String
            Select Case state
                Case LocalPlayerInput.PadStatus.KeyboardOnly : hint = "Solo tastiera"
                Case LocalPlayerInput.PadStatus.Suspended : hint = $"Pad {slot + 1} · sospeso"
                Case LocalPlayerInput.PadStatus.Searching : hint = $"Pad {slot + 1} · ricerca"
                Case LocalPlayerInput.PadStatus.Disconnected : hint = $"Pad {slot + 1} · assente"
                Case LocalPlayerInput.PadStatus.WaitForNeutral : hint = $"Pad {slot + 1} · rilascia i tasti"
                Case Else : hint = $"Pad {slot + 1} · pronto"
            End Select
            Dim role = If(cable.Kind <> GBACore.LocalCableKind.Multiplayer, $"P{i + 1} · UNITÀ {i + 1}", If(i = 0, "P1 · GENITORE", "P2 · FIGLIO"))
            seatLabels(i).Text = role & "  /  " & hint & "  /  " & romNames(i)
            For Each item As ToolStripMenuItem In seatMenus(i).DropDownItems
                item.Checked = CInt(item.Tag) = slot
            Next
        Next
    End Sub

    Private Sub SetInputPopup(open As Boolean)
        inputPopup = open
        UpdateInputGate()
    End Sub

    Private Sub UpdateInputGate()
        If playerInput Is Nothing Then Return
        playerInput.EnableInput(windowActive AndAlso clock.Enabled AndAlso Not inputPopup)
        ShowAssignments()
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
        StartSessionClock()
    End Sub

    Private Shared Function SourceName(value As LocalLinkAudio.Source) As String
        Select Case value
            Case LocalLinkAudio.Source.Both : Return "Entrambi"
            Case LocalLinkAudio.Source.Parent : Return "Solo P1"
            Case LocalLinkAudio.Source.Child : Return "Solo P2"
            Case Else : Return "Muto"
        End Select
    End Function

    Private Sub UpdateAudioMenu()
        audioButton.Text = "Audio: " & SourceName(listener) & " (F6)"
        For Each item As ToolStripMenuItem In audioButton.DropDownItems
            item.Checked = DirectCast(item.Tag, LocalLinkAudio.Source) = listener
        Next
    End Sub

    Private Sub SetListener(value As LocalLinkAudio.Source)
        listener = value
        UpdateAudioMenu()
        If clock.Enabled Then OpenSpeaker()
    End Sub

    Private Sub CloseSpeaker()
        monitor?.StopOutput()
        Dim old = speaker
        speaker = Nothing
        outputStarted = False
        If old Is Nothing Then Return
        RemoveHandler old.PlaybackStopped, AddressOf PlaybackEnded
        Try
            ' Dispose chiama waveOutReset: Pause da solo lascerebbe i vecchi buffer nel driver.
            old.Dispose()
        Catch ex As Exception
            audioNotice = "Audio non disponibile: " & ex.Message
        End Try
    End Sub

    Private Sub PlaybackEnded(sender As Object, e As StoppedEventArgs)
        ' WaveOutEvent è costruito sul thread WinForms; ignora notifiche di una sessione già chiusa.
        If Not Object.ReferenceEquals(sender, speaker) Then Return
        AudioUnavailable(If(e.Exception?.Message, "uscita arrestata"))
    End Sub

    Private Sub AudioUnavailable(detail As String)
        CloseSpeaker()
        audioNotice = "Audio non disponibile (F6 per riprovare): " & detail
        status.Text = audioNotice
    End Sub

    Private Sub OpenSpeaker()
        CloseSpeaker()
        audioNotice = ""
        If listener = LocalLinkAudio.Source.Muted Then Return
        Try
            Dim volume = ConfigManager.CurrentConfig.Volume
            If Not Single.IsFinite(volume) Then volume = 1.0F
            Dim stream = monitor.BeginOutput(listener, Math.Clamp(volume, 0.0F, 1.0F))
            speaker = New WaveOutEvent With {.DesiredLatency = 60, .NumberOfBuffers = 3}
            AddHandler speaker.PlaybackStopped, AddressOf PlaybackEnded
            speaker.Init(stream)
        Catch ex As Exception
            AudioUnavailable(ex.Message)
        End Try
    End Sub

    Private Sub StartSessionClock()
        OpenSpeaker()
        frameDebt = 0
        lastTick = Stopwatch.GetTimestamp()
        clock.Start()
        UpdateInputGate()
    End Sub

    Private Sub StartBufferedAudio()
        If speaker Is Nothing OrElse outputStarted OrElse monitor.QueuedBytes < 8192 Then Return
        Try
            speaker.Play()
            outputStarted = True
        Catch ex As Exception
            AudioUnavailable(ex.Message)
        End Try
    End Sub

    Private Sub AdvancePair(sender As Object, e As EventArgs)
        Try
            playerInput.Poll(Environment.TickCount64)
            parentCore.KeyState = playerInput.Pins(Seat.Parent)
            childCore.KeyState = playerInput.Pins(Seat.Child)
            ShowAssignments()
            ' Un tick di Windows non dura necessariamente un frame. Non accumulare
            ' secondi di recupero dopo un dialogo, una sospensione o una macchina lenta.
            Dim now = Stopwatch.GetTimestamp()
            frameDebt = Math.Min(frameDebt + (now - lastTick) / CDbl(Stopwatch.Frequency), 3 * FrameSeconds)
            lastTick = now
            Dim readyFrames As Integer = 0
            While frameDebt >= FrameSeconds
                readyFrames = readyFrames Or cable.Advance(FrameClocks, draw:=True)
                frameDebt -= FrameSeconds
            End While
            StartBufferedAudio()
            If (readyFrames And 1) <> 0 Then parentScreen.Present(parentCore.FramePixels)
            If (readyFrames And 2) <> 0 Then childScreen.Present(childCore.FramePixels)
            ticks += 1
            If ticks Mod 15 = 1 Then
                Dim link = If(cable.Ready, "Cavo pronto", "Cavo in attesa")
                Dim sound = If(audioNotice <> "", audioNotice, If(outputStarted, "Stereo 44,1 kHz", If(listener = LocalLinkAudio.Source.Muted, "Muto", "Avvio audio…")))
                Dim countLabel = If(cable.Kind = GBACore.LocalCableKind.Uart, "Byte trasmessi", "Scambi completati")
                status.Text = $"{link}    ·    {countLabel}: {cable.CompletedTransfers:N0}    ·    {sound}"
            End If
        Catch ex As Exception
            clock.Stop()
            UpdateInputGate()
            CloseSpeaker()
            status.Text = "Sessione interrotta: " & ex.Message
        End Try
    End Sub

    Private Sub TogglePause()
        If clock.Enabled Then
            clock.Stop()
            UpdateInputGate()
            CloseSpeaker()
            pauseButton.Text = "Riprendi (F8)"
            status.Text = $"In pausa    ·    Scambi completati: {cable.CompletedTransfers:N0}"
        Else
            pauseButton.Text = "Pausa (F8)"
            StartSessionClock()
        End If
    End Sub

    Private Sub ChooseCheckpoint(save As Boolean)
        Dim wasRunning = clock.Enabled
        clock.Stop() ' Anche i timer WinForms possono scattare nel loop di un dialogo modale.
        UpdateInputGate()
        CloseSpeaker()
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
            ' I pad attenderanno il neutro; la fotografia del gioco non cambia i posti host.
            If wasRunning Then StartSessionClock()
        End Try
    End Sub

    Protected Overrides Function ProcessCmdKey(ByRef msg As Message, keyData As Keys) As Boolean
        If keyData >= Keys.F5 AndAlso keyData <= Keys.F9 Then
            If (msg.LParam.ToInt64() And &H40000000L) = 0 Then
                If keyData = Keys.F6 Then
                    SetListener(CType((CInt(listener) + 1) Mod 4, LocalLinkAudio.Source))
                ElseIf keyData = Keys.F7 Then
                    SwapControllers()
                ElseIf keyData = Keys.F8 Then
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
            playerInput.KeyChange(Seat.Parent, CUShort(mask), down)
        ElseIf ChildMap.TryGetValue(e.KeyCode, mask) Then
            playerInput.KeyChange(Seat.Child, CUShort(mask), down)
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

    Protected Overrides Function ProcessKeyEventArgs(ByRef msg As Message) As Boolean
        ' I tasti di gioco sono livelli. Un autorepeat dopo una finestra modale
        ' non equivale a una nuova pressione fisica.
        If msg.Msg = &H100 AndAlso (msg.LParam.ToInt64() And &H40000000L) <> 0 Then
            Dim key = CType(msg.WParam.ToInt32(), Keys)
            If ParentMap.ContainsKey(key) OrElse ChildMap.ContainsKey(key) Then Return True
        End If
        Return MyBase.ProcessKeyEventArgs(msg)
    End Function

    Protected Overrides Sub OnActivated(e As EventArgs)
        MyBase.OnActivated(e)
        windowActive = True
        UpdateInputGate()
    End Sub

    Protected Overrides Sub OnDeactivate(e As EventArgs)
        windowActive = False
        UpdateInputGate()
        MyBase.OnDeactivate(e)
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then
            clock.Dispose()
            CloseSpeaker()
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
