Imports System.Diagnostics
Imports Seat = WinFormsApp1.LocalPlayerInput.Seat
Imports NAudio.Wave
Imports LinkCheckpoint = WinFormsApp1.GBACore.MultiplayerCable.LinkCheckpoint

' Core, ingressi, archivio opzionale e cavo condividono un solo thread. Nessun accesso ai file batteria singoli.
Friend NotInheritable Class LocalLinkForm
    Inherits Form

    Private ReadOnly machines As GBACore()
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
    Private ReadOnly screens As GbaScreen()
    Private ReadOnly audioModes As LocalLinkAudio.Source()
    Private ReadOnly status As New Label()
    Private ReadOnly playerInput As LocalPlayerInput
    Private ReadOnly controllerMenu As New ToolStripDropDownButton("Controller")
    Private ReadOnly seatMenus As ToolStripMenuItem()
    Private ReadOnly seatLabels As Label()
    Private ReadOnly romNames As String()
    Private ReadOnly shownSlots As Integer()
    Private ReadOnly shownStates As LocalPlayerInput.PadStatus()
    Private windowActive, inputPopup As Boolean
    Private ticks As Integer
    Private lastSlot, initialDirectory, suggestedName As String
    Private ReadOnly pauseButton As New ToolStripButton("Pausa (F8)")

    Private ReadOnly startPaused As Boolean
    Private ReadOnly archiveFile As String
    Private nextBatteryCheck As Long
    Private batteryFault As Boolean
    Private lastBatteryWrite As String = ""

    Private ReadOnly returnArchiveView As Boolean
    Private committedTeam As GBACore.CartridgeExchange

    Friend ReadOnly Property LastCommittedTeam As GBACore.CartridgeExchange
        Get
            Return committedTeam
        End Get
    End Property

    Public Sub New(paths As String(), bios As String, kind As GBACore.LocalCableKind, Optional archive As String = Nothing,
                   Optional verifiedArchive As GBACore.CartridgeExchange = Nothing, Optional checkpoint As LinkCheckpoint = Nothing)
        If checkpoint IsNot Nothing AndAlso (archive IsNot Nothing OrElse verifiedArchive IsNot Nothing) Then
            Throw New ArgumentException("Un checkpoint si apre senza archivio progressi.")
        End If
        If paths.Length < 2 OrElse paths.Length > 4 Then Throw New ArgumentException("Servono da due a quattro cartucce.")
        If verifiedArchive IsNot Nothing Then
            If archive IsNot Nothing Then Throw New ArgumentException("Scegliere un solo archivio progressi.")
            archive = verifiedArchive.ArchivePath
            returnArchiveView = True
        End If
        If archive IsNot Nothing Then archiveFile = IO.Path.GetFullPath(archive)
        Dim group = paths.Length > 2
        If group AndAlso kind <> GBACore.LocalCableKind.Multiplayer Then Throw New ArgumentException("Tre o quattro GBA richiedono il cavo multiplayer a 16 bit.")
        Dim titleName As String
        Select Case kind
            Case GBACore.LocalCableKind.Multiplayer : titleName = If(group, $"Multiplayer locale · {paths.Length} GBA", "Multiplayer locale")
            Case GBACore.LocalCableKind.NormalSerial : titleName = "Seriale normale"
            Case GBACore.LocalCableKind.Uart : titleName = "UART locale"
            Case Else : Throw New ArgumentOutOfRangeException(NameOf(kind))
        End Select
        Me.Text = "VB-GBA | " & titleName
        Me.StartPosition = FormStartPosition.CenterScreen
        Me.ClientSize = New Size(1000, If(group, Math.Min(816, Math.Max(520, Screen.PrimaryScreen.WorkingArea.Height - 90)), 535))
        Me.MinimumSize = New Size(690, 390)
        Me.KeyPreview = True
        Me.BackColor = Color.FromArgb(21, 27, 36)
        Me.ForeColor = Color.WhiteSmoke
        Me.AutoScaleMode = AutoScaleMode.Dpi

        machines = paths.Select(Function(path) Boot(path, bios)).ToArray()
        Select Case kind
            Case GBACore.LocalCableKind.NormalSerial : cable = GBACore.MultiplayerCable.ConnectNormal(machines(0), machines(1))
            Case GBACore.LocalCableKind.Uart : cable = GBACore.MultiplayerCable.ConnectUart(machines(0), machines(1))
            Case Else : cable = If(group, GBACore.MultiplayerCable.ConnectGroup(machines), GBACore.MultiplayerCable.Connect(machines(0), machines(1)))
        End Select
        Dim count = machines.Length
        romNames = paths.Select(Function(path) IO.Path.GetFileName(path)).ToArray()
        playerInput = New LocalPlayerInput(New WindowsGamepads(), count)
        screens = New GbaScreen(count - 1) {}
        seatLabels = New Label(count - 1) {}
        shownSlots = Enumerable.Repeat(-2, count).ToArray()
        shownStates = New LocalPlayerInput.PadStatus(count - 1) {}
        seatMenus = New ToolStripMenuItem(count - 1) {}
        For i = 0 To count - 1
            Dim role = If(kind <> GBACore.LocalCableKind.Multiplayer, $"Unità {i + 1}", If(i = 0, "Genitore", "Figlio"))
            seatMenus(i) = New ToolStripMenuItem($"P{i + 1} · {role}")
        Next
        monitor = cable.OpenAudioMonitor()
        listener = If(ConfigManager.CurrentConfig.EnableAudio, LocalLinkAudio.Source.Both, LocalLinkAudio.Source.Muted)
        Dim seats = {LocalLinkAudio.Source.Parent, LocalLinkAudio.Source.Child, LocalLinkAudio.Source.Third, LocalLinkAudio.Source.Fourth}
        audioModes = {LocalLinkAudio.Source.Both}.Concat(seats.Take(count)).Append(LocalLinkAudio.Source.Muted).ToArray()

        initialDirectory = IO.Path.GetDirectoryName(IO.Path.GetFullPath(paths(0)))
        suggestedName = IO.Path.GetFileNameWithoutExtension(paths(0)) & If(group, "-gruppo.gbagroup", "-coppia.gbalink")
        Dim bands = If(group, 2, 1)
        Dim grid As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 2 + 3 * bands, .Padding = New Padding(10, 5, 10, 5)
        }
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
        grid.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, If(group, 26, 32)))
        For i = 1 To bands
            grid.RowStyles.Add(New RowStyle(SizeType.Absolute, If(group, 24, 30)))
            grid.RowStyles.Add(New RowStyle(SizeType.Percent, 100.0F / bands))
            grid.RowStyles.Add(New RowStyle(SizeType.Absolute, 56))
        Next
        grid.RowStyles.Add(New RowStyle(SizeType.Absolute, If(group, 26, 30)))
        Me.Controls.Add(grid)
        Dim toolbar As New ToolStrip With {
            .GripStyle = ToolStripGripStyle.Hidden, .Dock = DockStyle.Top, .TabStop = False,
            .BackColor = Me.BackColor, .ForeColor = Me.ForeColor
        }
        Dim saveButton As New ToolStripButton(If(group, "Salva gruppo… (F5)", "Salva coppia… (F5)"))
        Dim loadButton As New ToolStripButton(If(group, "Apri gruppo… (F9)", "Apri coppia… (F9)"))
        AddHandler saveButton.Click, Sub() ChooseCheckpoint(save:=True)
        AddHandler loadButton.Click, Sub() ChooseCheckpoint(save:=False)
        AddHandler pauseButton.Click, Sub() TogglePause()
        For Each value In audioModes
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
        If archiveFile IsNot Nothing Then
            Dim sync As New ToolStripButton("Scrivi progressi (F4)") With {
                .ToolTipText = "Scrive le modifiche delle cartucce; non salva la CPU o il cavo."
            }
            AddHandler sync.Click, Sub() FlushProgress(manual:=True)
            toolbar.Items.Add(New ToolStripSeparator())
            toolbar.Items.Add(sync)
        End If
        Me.Controls.Add(toolbar)

        Dim modeName = If(kind = GBACore.LocalCableKind.NormalSerial, "SERIALE NORMALE 8/32 BIT", titleName.ToUpperInvariant())
        Dim profile = If(archiveFile Is Nothing, "", "    /    ARCHIVIO  " & IO.Path.GetFileName(archiveFile))
        If checkpoint IsNot Nothing Then profile = "    /    CHECKPOINT  " & IO.Path.GetFileName(checkpoint.CheckpointPath)
        Dim title = Caption("VB-GBA   /   " & modeName & "     ·     " & If(bios Is Nothing, "HLE", "BIOS") & profile, Color.White)
        grid.Controls.Add(title, 0, 0)
        grid.SetColumnSpan(title, 2)
        Dim inks = {Color.FromArgb(117, 214, 244), Color.FromArgb(252, 196, 111), Color.FromArgb(133, 223, 166), Color.FromArgb(219, 170, 246)}
        Dim hints = {
            "Frecce: direzione    Z / X: A / B    C / V: L / R" & vbCrLf & "Invio: Start    Backspace: Select",
            "WASD: direzione    J / K: A / B    U / I: L / R" & vbCrLf & "P: Start    O: Select",
            "T/F/G/H: direzione    Y / N: A / B    E / M: L / R" & vbCrLf & "B: Start    R: Select",
            "8/4/2/6: direzione    1 / 3: A / B    7 / 9: L / R" & vbCrLf & "0: Start    5: Select   (fila numerica)"
        }
        For i = 0 To count - 1
            Dim col = i Mod 2, row = 1 + 3 * (i \ 2)
            seatLabels(i) = Caption("", inks(i))
            screens(i) = New GbaScreen With {.IntegerScale = Not group}
            grid.Controls.Add(seatLabels(i), col, row)
            grid.Controls.Add(screens(i), col, row + 1)
            grid.Controls.Add(Caption(hints(i), inks(i)), col, row + 2)
        Next
        If count = 3 Then grid.Controls.Add(Caption("P4  /  Posto non collegato", Color.Silver), 1, 4)
        ShowAssignments()
        status.Dock = DockStyle.Fill
        status.TextAlign = ContentAlignment.MiddleLeft
        status.Text = "In attesa del collegamento delle cartucce."
        grid.Controls.Add(status, 0, grid.RowCount - 1)
        grid.SetColumnSpan(status, 2)
        AddHandler clock.Tick, AddressOf AdvancePair
        Try
            If checkpoint IsNot Nothing Then
                ' Prima di mostrare la finestra: nessun tick, ingresso o campione di avvio.
                checkpoint.Restore(cable)
                PresentScreens()
                startPaused = True
                pauseButton.Text = "Riprendi (F8)"
                Dim unit = If(kind = GBACore.LocalCableKind.Uart, "Byte trasmessi", "Scambi completati")
                Dim pending = If(checkpoint.TransferInProgress, "    ·    Trasferimento in corso", "")
                status.Text = $"In pausa    ·    F8 per riprendere    ·    {unit}: {cable.CompletedTransfers:N0}{pending}"
                initialDirectory = IO.Path.GetDirectoryName(checkpoint.CheckpointPath)
                suggestedName = IO.Path.GetFileNameWithoutExtension(checkpoint.CheckpointPath) & "-ripresa" & IO.Path.GetExtension(checkpoint.CheckpointPath)
            ElseIf verifiedArchive IsNot Nothing Then
                cable.OpenVerifiedCartridgeArchive(verifiedArchive)
            ElseIf archiveFile IsNot Nothing Then
                cable.OpenCartridgeArchive(archiveFile)
            End If
        Catch
            Dispose()
            Throw
        End Try
    End Sub

    Private Sub BuildControllerMenu()
        controllerMenu.ToolTipText = "Assegna i controller XInput · F7 scambia solo i pad"
        AddHandler controllerMenu.DropDownOpening, Sub() RefreshControllerList()
        For i = 0 To machines.Length - 1
            Dim current = CType(i, Seat)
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
        Dim swap As New ToolStripMenuItem(If(machines.Length > 2, "Ruota i pad (F7)", "Scambia i pad (F7)"))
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
        playerInput.RotatePads()
        ShowAssignments()
    End Sub

    Private Sub ShowAssignments()
        For i = 0 To machines.Length - 1
            Dim player = CType(i, Seat), slot = playerInput.SlotFor(player), state = playerInput.StatusFor(player)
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
            Dim role = If(cable.Kind <> GBACore.LocalCableKind.Multiplayer, $"P{i + 1} · UNITÀ {i + 1}", If(i = 0, "P1 · GENITORE", $"P{i + 1} · FIGLIO"))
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
        If Not startPaused Then StartSessionClock()
    End Sub

    Private Sub PresentScreens()
        For i = 0 To machines.Length - 1
            screens(i).Present(machines(i).FramePixels)
        Next
    End Sub

    Private Function SourceName(value As LocalLinkAudio.Source) As String
        Select Case value
            Case LocalLinkAudio.Source.Both : Return If(machines.Length = 2, "Entrambi", "Tutti")
            Case LocalLinkAudio.Source.Third : Return "Solo P3"
            Case LocalLinkAudio.Source.Fourth : Return "Solo P4"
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
        If batteryFault AndAlso Not FlushProgress(manual:=False) Then Return
        nextBatteryCheck = Environment.TickCount64 + 2000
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
            For i = 0 To machines.Length - 1
                machines(i).KeyState = playerInput.Pins(CType(i, Seat))
            Next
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
            For i = 0 To machines.Length - 1
                If (readyFrames And (1 << i)) <> 0 Then screens(i).Present(machines(i).FramePixels)
            Next
            If archiveFile IsNot Nothing AndAlso Environment.TickCount64 >= nextBatteryCheck Then
                nextBatteryCheck = Environment.TickCount64 + 2000
                If Not FlushProgress(manual:=False) Then Return
            End If
            ticks += 1
            If ticks Mod 15 = 1 Then
                Dim link = If(cable.Ready, "Cavo pronto", "Cavo in attesa")
                Dim sound = If(audioNotice <> "", audioNotice, If(outputStarted, "Stereo 44,1 kHz", If(listener = LocalLinkAudio.Source.Muted, "Muto", "Avvio audio…")))
                Dim countLabel = If(cable.Kind = GBACore.LocalCableKind.Uart, "Byte trasmessi", "Scambi completati")
                Dim progress = If(lastBatteryWrite = "", "", "    ·    " & lastBatteryWrite)
                status.Text = $"{link}    ·    {countLabel}: {cable.CompletedTransfers:N0}    ·    {sound}{progress}"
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
            If Not FlushProgress(manual:=False) Then Return
            status.Text = $"In pausa    ·    Scambi completati: {cable.CompletedTransfers:N0}"
        Else
            pauseButton.Text = "Pausa (F8)"
            StartSessionClock()
        End If
    End Sub

    Private Sub ChooseCheckpoint(save As Boolean)
        Dim wasRunning = clock.Enabled, group = machines.Length > 2
        clock.Stop() ' Anche i timer WinForms possono scattare nel loop di un dialogo modale.
        UpdateInputGate()
        CloseSpeaker()
        Try
            Using picker As FileDialog = If(save, DirectCast(New SaveFileDialog With {.OverwritePrompt = True}, FileDialog),
                                            New OpenFileDialog With {.CheckFileExists = True})
                picker.Title = If(group, If(save, "Salva gruppo multiplayer", "Ripristina gruppo multiplayer"),
                                  If(save, "Salva entrambi i GBA", "Ripristina entrambi i GBA"))
                picker.Filter = If(group, "Gruppo VB-GBA (*.gbagroup)|*.gbagroup", "Partita a due VB-GBA (*.gbalink)|*.gbalink")
                picker.DefaultExt = If(group, "gbagroup", "gbalink")
                picker.RestoreDirectory = True
                picker.InitialDirectory = If(lastSlot Is Nothing, initialDirectory, IO.Path.GetDirectoryName(lastSlot))
                picker.FileName = If(lastSlot IsNot Nothing, IO.Path.GetFileName(lastSlot), If(save, suggestedName, ""))
                If picker.ShowDialog(Me) <> DialogResult.OK Then Return
                Dim path = picker.FileName
                If save Then
                    If group Then cable.SaveGroupState(path) Else cable.SavePairState(path)
                Else
                    If group Then cable.LoadGroupState(path) Else cable.LoadPairState(path)
                    PresentScreens()
                End If
                lastSlot = path
                Dim action = If(group, If(save, "Gruppo salvato: ", "Gruppo ripristinato: "), If(save, "Coppia salvata: ", "Coppia ripristinata: "))
                status.Text = action & IO.Path.GetFileName(path) &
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
        If keyData = Keys.F4 AndAlso archiveFile IsNot Nothing Then
            If (msg.LParam.ToInt64() And &H40000000L) = 0 Then FlushProgress(manual:=True)
            Return True
        End If
        If keyData >= Keys.F5 AndAlso keyData <= Keys.F9 Then
            If (msg.LParam.ToInt64() And &H40000000L) = 0 Then
                If keyData = Keys.F6 Then
                    SetListener(audioModes((Array.IndexOf(audioModes, listener) + 1) Mod audioModes.Length))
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

    Private Shared ReadOnly ThirdMap As New Dictionary(Of Keys, Integer) From {
        {Keys.Y, 1}, {Keys.N, 2}, {Keys.R, 4}, {Keys.B, 8},
        {Keys.H, 16}, {Keys.F, 32}, {Keys.T, 64}, {Keys.G, 128}, {Keys.M, 256}, {Keys.E, 512}
    }
    Private Shared ReadOnly FourthMap As New Dictionary(Of Keys, Integer) From {
        {Keys.D1, 1}, {Keys.D3, 2}, {Keys.D5, 4}, {Keys.D0, 8},
        {Keys.D6, 16}, {Keys.D4, 32}, {Keys.D8, 64}, {Keys.D2, 128}, {Keys.D9, 256}, {Keys.D7, 512}
    }
    Private Shared ReadOnly KeyboardMaps As Dictionary(Of Keys, Integer)() = {ParentMap, ChildMap, ThirdMap, FourthMap}

    Private Function KeySeat(code As Keys, ByRef mask As Integer) As Integer
        If machines IsNot Nothing Then
            For i = 0 To machines.Length - 1
                If KeyboardMaps(i).TryGetValue(code, mask) Then Return i
            Next
        End If
        Return -1
    End Function

    Protected Overrides Function IsInputKey(keyData As Keys) As Boolean
        Dim code = keyData And Keys.KeyCode
        Dim mask As Integer
        Return KeySeat(code, mask) >= 0 OrElse MyBase.IsInputKey(keyData)
    End Function

    Private Sub SetKey(e As KeyEventArgs, down As Boolean)
        Dim mask As Integer
        Dim seatNumber = KeySeat(e.KeyCode, mask)
        If seatNumber < 0 Then Return
        playerInput.KeyChange(CType(seatNumber, Seat), CUShort(mask), down)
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
            Dim mask As Integer
            If KeySeat(key, mask) >= 0 Then Return True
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

    Private Function FlushProgress(manual As Boolean) As Boolean
        If archiveFile Is Nothing Then Return True
        Try
            Dim mask = cable.FlushCartridgeArchive()
            If mask <> 0 Then
                Dim seats = Enumerable.Range(0, machines.Length).Where(Function(i) (mask And (1 << i)) <> 0)
                lastBatteryWrite = "Progressi scritti: " & String.Join(", ", seats.Select(Function(i) $"P{i + 1}"))
            End If
            batteryFault = False
            If manual Then status.Text = If(mask = 0, "Archivio aggiornato. Nessuna modifica in attesa.", lastBatteryWrite)
            Return True
        Catch ex As Exception When TypeOf ex Is IO.IOException OrElse TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is IO.InvalidDataException
            batteryFault = True
            clock.Stop()
            UpdateInputGate()
            CloseSpeaker()
            pauseButton.Text = "Riprendi (F8)"
            status.Text = "In pausa. Progressi non scritti: " & ex.Message & "   ·   F4: riprova. F5: salva un checkpoint."
            Return False
        End Try
    End Function

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        MyBase.OnFormClosing(e)
        If e.Cancel OrElse Not cable.HasCartridgeArchive Then Return
        If Not FlushProgress(manual:=False) Then
            Dim message = "L'archivio non è stato aggiornato. Uscire e scartare le modifiche non scritte?" & vbCrLf &
                          "Scegli No per restare in pausa: puoi riprovare con F4 o conservare la partita con F5."
            If MessageBox.Show(Me, message, "Progressi non scritti", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                               MessageBoxDefaultButton.Button2) <> DialogResult.Yes Then
                e.Cancel = True
                Return
            End If
        End If
        clock.Stop()
        If returnArchiveView Then committedTeam = cable.CurrentCartridgeView()
        cable.CloseCartridgeArchive(discardPending:=True) ' Già sincronizzato oppure scarto esplicitamente confermato.
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then
            clock.Dispose()
            CloseSpeaker()
            If cable IsNot Nothing Then cable.Dispose()
        End If
        MyBase.Dispose(disposing)
    End Sub

End Class
