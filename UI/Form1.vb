Imports System.Runtime.InteropServices

Public Class Form1
    Private Emulator As New GBACore()
    Private diagnosticLoopback As GBACore.GpioLink
    Private EmulationThread As Threading.Thread
    Private running As Boolean
    Private batteryFlushRequested As Integer
    Private Property EmulationRunning As Boolean
        Get
            Return Threading.Volatile.Read(running)
        End Get
        Set(value As Boolean)
            Threading.Volatile.Write(running, value)
        End Set
    End Property
    Private DisplayBitmap As Bitmap
    Private CurrentRomPath As String = ""
    Private WasRunningBeforeDeactivate As Boolean = False
    Private IsAppActive As Boolean = True

    Private RecentROMs As New List(Of String)
    Private RecentROMsFile As String = System.IO.Path.Combine(AppDomain.CurrentDomain.BaseDirectory, "recent_roms.txt")
    Private WithEvents SaveTimer As New System.Windows.Forms.Timer()

    Private KeyboardState As UShort = 1023 ' solo thread della finestra
    Private ReadOnly inputTimeline As New KeypadTimeline()
    Private nextGamepadPoll As Long
    Private _fastForwardPressed As Integer = 0

    Private ReadOnly gamepads As New WindowsGamepads()

    <DllImport("user32.dll")>
    Private Shared Function GetAsyncKeyState(vKey As Integer) As Short
    End Function

    Private Shared Function WindowIcon(name As String) As System.Drawing.Icon
        Using stream = GetType(Form1).Assembly.GetManifestResourceStream("WindowIcons." & name & ".ico")
            Return New System.Drawing.Icon(stream)
        End Using
    End Function

    Public Sub New()
        InitializeComponent()
        Dim pairItem As New ToolStripMenuItem("Multiplayer locale (2 GBA)…")
        AddHandler pairItem.Click, Sub() ChooseLocalLink(GBACore.LocalCableKind.Multiplayer)
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), pairItem)
        Dim groupItem As New ToolStripMenuItem("Multiplayer locale (3 o 4 GBA)")
        For count = 3 To 4
            Dim seats = count
            Dim item As New ToolStripMenuItem($"{seats} giocatori…")
            AddHandler item.Click, Sub() ChooseLocalLink(GBACore.LocalCableKind.Multiplayer, seats)
            groupItem.DropDownItems.Add(item)
        Next
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), groupItem)
        Dim persistentItem As New ToolStripMenuItem("Multiplayer con progressi di cartuccia")
        For count = 2 To 4
            Dim seats = count
            Dim item As New ToolStripMenuItem($"{seats} giocatori…")
            AddHandler item.Click, Sub() ChooseLocalLink(GBACore.LocalCableKind.Multiplayer, seats, persistent:=True)
            persistentItem.DropDownItems.Add(item)
        Next
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), persistentItem)
        Dim exchangeItem As New ToolStripMenuItem("Scambio salvataggi di cartuccia…")
        AddHandler exchangeItem.Click, Sub() ShowCartridgeTool(Nothing, CartridgePanel.Exchange)
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), exchangeItem)
        Dim teamItem As New ToolStripMenuItem("Componi squadra dai salvataggi…")
        AddHandler teamItem.Click, Sub() ShowCartridgeTool(Nothing, CartridgePanel.Compose)
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), teamItem)
        Dim reopenItem As New ToolStripMenuItem("Riapri squadra salvata…")
        AddHandler reopenItem.Click, Sub() ShowCartridgeTool(Nothing, CartridgePanel.Reopen)
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), reopenItem)
        Dim checkpointItem As New ToolStripMenuItem("Apri checkpoint multiplayer…")
        AddHandler checkpointItem.Click, Sub() ShowCartridgeTool(Nothing, CartridgePanel.Checkpoint)
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), checkpointItem)
        Dim serialItem As New ToolStripMenuItem("Cavo seriale normale (8/32 bit)…")
        AddHandler serialItem.Click, Sub() ChooseLocalLink(GBACore.LocalCableKind.NormalSerial)
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), serialItem)
        Dim uartItem As New ToolStripMenuItem("Cavo UART locale…")
        AddHandler uartItem.Click, Sub() ChooseLocalLink(GBACore.LocalCableKind.Uart)
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), uartItem)
        Dim joyItem As New ToolStripMenuItem("Host JoyBus locale…")
        AddHandler joyItem.Click, AddressOf ChooseJoyBus
        FileToolStripMenuItem.DropDownItems.Insert(FileToolStripMenuItem.DropDownItems.IndexOf(RecentROMsToolStripMenuItem), joyItem)

        Using iconStream = GetType(Form1).Assembly.GetManifestResourceStream("app.ico")
            Icon = New Icon(iconStream)
        End Using

        ToolStripManager.Renderer = New DarkModeRenderer()

        ConfigManager.Load()

        AddHandler Emulator.BreakpointHit, AddressOf OnBreakpointHit

        DisplayBitmap = New Bitmap(240, 160, Imaging.PixelFormat.Format32bppArgb)
        ScreenBox.Image = DisplayBitmap



        ' Auto-carica gba_bios.bin se presente nei percorsi comuni
        Dim baseDir As String = AppDomain.CurrentDomain.BaseDirectory
        Dim searchPaths As New List(Of String)

        ' Aggiungi percorsi relativi all'eseguibile
        searchPaths.Add(System.IO.Path.Combine(baseDir, "rom", "gba_bios.bin"))
        searchPaths.Add(System.IO.Path.Combine(baseDir, "rom", "bios.bin"))
        searchPaths.Add(System.IO.Path.Combine(baseDir, "gba_bios.bin"))
        searchPaths.Add(System.IO.Path.Combine(baseDir, "bios.bin"))

        ' Cerca risalendo i parent directory (utile per lo sviluppo)
        Dim currentParent = System.IO.Directory.GetParent(baseDir)
        For i As Integer = 1 To 5
            If currentParent IsNot Nothing Then
                searchPaths.Add(System.IO.Path.Combine(currentParent.FullName, "gba_bios.bin"))
                searchPaths.Add(System.IO.Path.Combine(currentParent.FullName, "bios.bin"))
                searchPaths.Add(System.IO.Path.Combine(currentParent.FullName, "rom", "gba_bios.bin"))
                searchPaths.Add(System.IO.Path.Combine(currentParent.FullName, "rom", "bios.bin"))
                currentParent = currentParent.Parent
            Else
                Exit For
            End If
        Next

        ' Prova a caricare da uno dei percorsi trovati
        Dim loaded As Boolean = False
        For Each path In searchPaths
            If System.IO.File.Exists(path) Then
                Emulator.LoadBIOS(path)
                loaded = True
                StatusLabelStatus.Text = "BIOS Caricato"
                Exit For
            End If
        Next

        If Not loaded Then
            ' Se non viene trovato, avvisa nel titolo
            StatusLabelStatus.Text = "BIOS NON Trovato"
        End If

        LoadRecentROMs()

        SaveTimer.Interval = 3000
        SaveTimer.Start()

        InitializeSaveStates()

        ApplySettings()
    End Sub

    ' Avvio di una ROM diagnostica senza leggere o riscrivere i salvataggi dell'utente.
    ' Come nel runner, il BIOS opzionale gestisce IRQ e SWI dopo il boot diretto.
    Private Sub StartTestRom(sender As Object, e As EventArgs) Handles Me.Shown
        Dim args = Environment.GetCommandLineArgs()
        If args.Length < 2 Then Return
        If args.Length = 2 AndAlso IsLinkCheckpoint(args(1)) Then
            ShowCartridgeTool(args(1), CartridgePanel.Checkpoint)
            BeginInvoke(Sub() Close())
            Return
        End If
        If args(1) = "--reopen-team" OrElse args(1) = "--open-checkpoint" Then
            Dim checkpoint = args(1) = "--open-checkpoint"
            If args.Length > 4 Then
                StatusLabelStatus.Text = If(checkpoint, "Uso: --open-checkpoint [checkpoint [cartella ROM]]",
                                                        "Uso: --reopen-team [archivio.gbacarts [cartella ROM]]")
                Return
            End If
            ShowCartridgeTool(If(args.Length >= 3, args(2), Nothing), If(checkpoint, CartridgePanel.Checkpoint, CartridgePanel.Reopen),
                              If(args.Length = 4, args(3), Nothing))
            BeginInvoke(Sub() Close())
            Return
        End If
        If args(1) = "--cartridge-exchange" OrElse args(1) = "--team-builder" Then
            If args.Length > 3 Then
                StatusLabelStatus.Text = "Uso: " & args(1) & " [archivio.gbacarts]"
                Return
            End If
            ShowCartridgeTool(If(args.Length = 3, args(2), Nothing), If(args(1) = "--team-builder", CartridgePanel.Compose, CartridgePanel.Exchange))
            BeginInvoke(Sub() Close())
            Return
        End If
        Dim archive As String = Nothing
        If args(1) = "--local-group" OrElse args(1) = "--local-multiplayer" OrElse args(1) = "--local-serial" OrElse args(1) = "--local-uart" Then
            Dim bankAt = Array.IndexOf(args, "--battery", 2)
            If bankAt >= 0 Then
                If bankAt + 1 >= args.Length OrElse String.IsNullOrWhiteSpace(args(bankAt + 1)) OrElse
                   args(bankAt + 1).StartsWith("--", StringComparison.Ordinal) OrElse Array.LastIndexOf(args, "--battery") <> bankAt Then
                    StatusLabelStatus.Text = "Specificare una sola opzione --battery <archivio.gbacarts>."
                    Return
                End If
                archive = args(bankAt + 1)
                Dim stripped = args.ToList()
                stripped.RemoveRange(bankAt, 2)
                args = stripped.ToArray()
            End If
        End If
        If args(1) = "--local-group" Then
            Try
                Dim count As Integer
                Dim usage = "Uso: --local-group <3|4> <ROM condivisa o una ROM per posto> [--bios <BIOS>] [--battery <archivio.gbacarts>]"
                If args.Length < 4 OrElse Not Integer.TryParse(args(2), count) OrElse (count <> 3 AndAlso count <> 4) Then Throw New ArgumentException(usage)
                Dim carts = args.Skip(3).ToList()
                Dim bios As String = Nothing
                Dim flag = carts.IndexOf("--bios")
                If flag >= 0 Then
                    If flag <> carts.Count - 2 OrElse flag = 0 Then Throw New ArgumentException(usage)
                    bios = carts(flag + 1)
                    carts.RemoveRange(flag, 2)
                End If
                If carts.Count = 1 Then carts = Enumerable.Repeat(carts(0), count).ToList()
                If carts.Count <> count Then Throw New ArgumentException(usage)
                ShowLocalLink(carts.ToArray(), bios, GBACore.LocalCableKind.Multiplayer, archive)
                BeginInvoke(Sub() Close())
            Catch ex As Exception
                StatusLabelStatus.Text = "Multiplayer: " & ex.Message
            End Try
            Return
        End If
        If args(1) = "--joybus-host" Then
            If args.Length < 3 OrElse args.Length > 4 Then
                StatusLabelStatus.Text = "Uso: --joybus-host <ROM GBA> [BIOS]"
                Return
            End If
            Try
                ShowJoyBus(args(2), If(args.Length = 4, args(3), Nothing))
                BeginInvoke(Sub() Close())
            Catch ex As Exception
                StatusLabelStatus.Text = "JoyBus: " & ex.Message
            End Try
            Return
        End If
        Dim linkKind As GBACore.LocalCableKind? = Nothing
        Select Case args(1)
            Case "--local-multiplayer" : linkKind = GBACore.LocalCableKind.Multiplayer
            Case "--local-serial" : linkKind = GBACore.LocalCableKind.NormalSerial
            Case "--local-uart" : linkKind = GBACore.LocalCableKind.Uart
        End Select
        If linkKind.HasValue Then
            If args.Length < 4 OrElse args.Length > 5 Then
                StatusLabelStatus.Text = "Uso: " & args(1) & " <ROM P1> <ROM P2> [BIOS] [--battery <archivio.gbacarts>]"
                Return
            End If
            Try
                ShowLocalLink({args(2), args(3)}, If(args.Length = 5, args(4), Nothing), linkKind.Value, archive)
                BeginInvoke(Sub() Close())
            Catch ex As Exception
                StatusLabelStatus.Text = "Multiplayer: " & ex.Message
            End Try
            Return
        End If
        Dim loopback = args(1) = "--test-gpio-loopback"
        If Not loopback AndAlso args(1) <> "--test-rom" Then Return
        If args.Length < 3 OrElse args.Length > 4 Then
            StatusLabelStatus.Text = "Uso: " & args(1) & " <ROM> [BIOS]"
            Return
        End If
        Try
            Emulator.LoadTestROM(args(2), If(args.Length = 4, args(3), Nothing))
        Catch ex As Exception When TypeOf ex Is IO.IOException OrElse TypeOf ex Is IO.InvalidDataException OrElse TypeOf ex Is UnauthorizedAccessException
            StatusLabelStatus.Text = ex.Message
            Return
        End Try
        Text = $"VB-GBA  |  {IO.Path.GetFileName(args(2))}  |  Test"
        StatusLabelStatus.Text = If(Emulator.UseBIOS, "Test · BIOS", "Test · HLE")
        If loopback Then
            diagnosticLoopback = GBACore.GpioLink.Loopback(Emulator)
            StatusLabelStatus.Text &= " · SO→SI"
        End If
        SetWindowScale(3)
        ResumeEmulation()
    End Sub

    Private Enum CartridgePanel
        Exchange
        Compose
        Reopen
        Checkpoint
    End Enum

    Private Shared Function IsLinkCheckpoint(path As String) As Boolean
        Dim ext = IO.Path.GetExtension(path)
        Return String.Equals(ext, ".gbalink", StringComparison.OrdinalIgnoreCase) OrElse
               String.Equals(ext, ".gbagroup", StringComparison.OrdinalIgnoreCase)
    End Function

    Private Sub ShowCartridgeTool(archive As String, kind As CartridgePanel, Optional folder As String = Nothing)
        Dim resumeSolo = EmulationRunning, resumeAutosave = SaveTimer.Enabled
        Try
            SaveTimer.Stop()
            PauseForFileAccess()
            If resumeSolo Then Emulator.APU?.StopAudio()
            Dim panel As Form
            Select Case kind
                Case CartridgePanel.Reopen, CartridgePanel.Checkpoint
                    panel = New ReopenTeamForm(archive, folder, checkpointMode:=(kind = CartridgePanel.Checkpoint))
                Case CartridgePanel.Compose : panel = New CartridgeTeamForm(archive)
                Case Else : panel = New CartridgeExchangeForm(archive)
            End Select
            Using panel
                panel.Icon = Me.Icon
                panel.ShowDialog(Me)
            End Using
        Catch ex As Exception
            Dim title = If(kind = CartridgePanel.Checkpoint, "Checkpoint multiplayer", "Progressi di cartuccia")
            MessageBox.Show(Me, ex.Message, title, MessageBoxButtons.OK, MessageBoxIcon.Warning)
        Finally
            If resumeAutosave Then SaveTimer.Start()
            If resumeSolo Then
                Emulator.APU?.ResumeAudio()
                ResumeEmulation()
            End If
        End Try
    End Sub

    Private Sub ChooseJoyBus(sender As Object, e As EventArgs)
        Dim resumeSolo = EmulationRunning
        Try
            PauseForFileAccess()
            If resumeSolo Then Emulator.APU?.StopAudio()
            Using picker As New OpenFileDialog With {.Filter = "GBA ROMs|*.gba", .Title = "JoyBus · Scegli la cartuccia del GBA"}
                If picker.ShowDialog(Me) = DialogResult.OK Then ShowJoyBus(picker.FileName, Nothing)
            End Using
        Catch ex As Exception
            MessageBox.Show(Me, ex.Message, "Host JoyBus", MessageBoxButtons.OK, MessageBoxIcon.Error)
        Finally
            If resumeSolo Then
                Emulator.APU?.ResumeAudio()
                ResumeEmulation()
            End If
        End Try
    End Sub

    Private Sub ShowJoyBus(rom As String, bios As String)
        Using panel As New JoyBusForm(rom, bios)
            panel.Icon = Me.Icon
            panel.ShowDialog(Me)
        End Using
    End Sub

    Private Sub ChooseLocalLink(kind As GBACore.LocalCableKind, Optional count As Integer = 2, Optional persistent As Boolean = False)
        Dim resumeSolo = EmulationRunning
        Try
            PauseForFileAccess()
            If resumeSolo Then Emulator.APU?.StopAudio()
            Using picker As New OpenFileDialog With {.Filter = "GBA ROMs|*.gba", .Title = "P1 · Scegli la prima cartuccia"}
                Dim carts(count - 1) As String
                For seat = 0 To count - 1
                    If seat > 0 Then picker.Title = $"P{seat + 1} · Scegli la cartuccia (Invio per usare la stessa)"
                    If picker.ShowDialog(Me) <> DialogResult.OK Then Return
                    carts(seat) = picker.FileName
                Next
                Dim archive As String = Nothing
                If persistent Then
                    Using bank As New OpenFileDialog With {
                        .Title = "Apri o crea un archivio progressi multiplayer",
                        .Filter = "Progressi cartucce VB-GBA (*.gbacarts)|*.gbacarts", .DefaultExt = "gbacarts",
                        .AddExtension = True, .CheckFileExists = False, .CheckPathExists = True,
                        .RestoreDirectory = True, .InitialDirectory = IO.Path.GetDirectoryName(carts(0)),
                        .FileName = IO.Path.GetFileNameWithoutExtension(carts(0)) & $"-{count}P.gbacarts"
                    }
                        If bank.ShowDialog(Me) <> DialogResult.OK Then Return
                        archive = bank.FileName
                    End Using
                End If
                ShowLocalLink(carts, Nothing, kind, archive)
            End Using
        Catch ex As Exception
            MessageBox.Show(Me, ex.Message, "Multiplayer locale", MessageBoxButtons.OK, MessageBoxIcon.Error)
        Finally
            If resumeSolo Then
                Emulator.APU?.ResumeAudio()
                ResumeEmulation()
            End If
        End Try
    End Sub

    Private Sub ShowLocalLink(paths As String(), bios As String, kind As GBACore.LocalCableKind, Optional archive As String = Nothing)
        Using pair As New LocalLinkForm(paths, bios, kind, archive)
            pair.Icon = Me.Icon
            pair.ShowDialog(Me)
        End Using
    End Sub

    Private Sub InitializeSaveStates()
        For i As Integer = 1 To 9
            Dim slotNum As Integer = i
            Dim item As New ToolStripMenuItem("Slot " & i)
            AddHandler item.Click, Sub(s, e) UseSlot(slotNum, save:=True)
            SaveStateToolStripMenuItem.DropDownItems.Add(item)
        Next
    End Sub

    Public Sub UpdateLoadStatesMenu()
        LoadStateToolStripMenuItem.DropDownItems.Clear()
        If CurrentRomPath = "" Then Return

        Dim hasStates As Boolean = False
        For i As Integer = 1 To 9
            Dim slotNum As Integer = i
            Dim statePath = System.IO.Path.ChangeExtension(CurrentRomPath, ".st" & slotNum)
            If System.IO.File.Exists(statePath) Then
                hasStates = True
                Dim item As New ToolStripMenuItem("Load Slot " & slotNum)
                AddHandler item.Click, Sub(s, e) UseSlot(slotNum, save:=False)
                LoadStateToolStripMenuItem.DropDownItems.Add(item)
            End If
        Next
        If Not hasStates Then
            Dim emptyItem As New ToolStripMenuItem("Nessun salvataggio trovato")
            emptyItem.Enabled = False
            LoadStateToolStripMenuItem.DropDownItems.Add(emptyItem)
        End If
    End Sub

    Private Sub PauseForFileAccess()
        PauseEmulation()
        If EmulationThread IsNot Nothing AndAlso EmulationThread.IsAlive Then
            Throw New InvalidOperationException("Emulatore ancora occupato. Riprova fra poco.")
        End If
    End Sub

    Private Sub FlushBattery()
        If CurrentRomPath <> "" AndAlso Emulator.BatteryModified Then
            Emulator.SaveBattery(IO.Path.ChangeExtension(CurrentRomPath, ".sav"))
        End If
    End Sub

    Private Sub UseSlot(number As Integer, save As Boolean)
        If CurrentRomPath = "" Then Return
        Dim wasRunning = EmulationRunning
        Try
            PauseForFileAccess()
            Dim path = IO.Path.ChangeExtension(CurrentRomPath, ".st" & number)
            If save Then
                Emulator.SaveState(path)
                UpdateLoadStatesMenu()
                StatusLabelStatus.Text = $"Slot {number} salvato"
            Else
                FlushBattery()
                Emulator.LoadState(path)
                Emulator.RenderFrame()
                DisplayFrame()
                StatusLabelStatus.Text = $"Slot {number} caricato"
            End If
        Catch ex As Exception
            MessageBox.Show($"Slot {number}: {ex.Message}", "VB-GBA", MessageBoxButtons.OK, MessageBoxIcon.Error)
        Finally
            If wasRunning Then ResumeEmulation()
        End Try
    End Sub

    Public Sub PauseEmulation()
        EmulationRunning = False
        If EmulationThread IsNot Nothing AndAlso EmulationThread.IsAlive Then
            If Threading.Thread.CurrentThread.ManagedThreadId <> EmulationThread.ManagedThreadId Then
                EmulationThread.Join(500)
            End If
        End If
    End Sub

    Private Sub OnBreakpointHit(sender As Object, e As EventArgs)
        Me.BeginInvoke(Sub()
                           PauseEmulation()
                           MessageBox.Show("Breakpoint Hit at " & Hex(Emulator.PC).PadLeft(8, "0"c), "Debugger", MessageBoxButtons.OK, MessageBoxIcon.Information)
                       End Sub)
    End Sub

    Public Sub ResumeEmulation()
        If Emulator.IsRunning AndAlso Not EmulationRunning Then
            If EmulationThread IsNot Nothing AndAlso EmulationThread.IsAlive Then Return
            StartEmulationThread()
        End If
    End Sub

    Private Sub StartEmulationThread()
        EmulationRunning = True
        EmulationThread = New Threading.Thread(AddressOf EmulationLoop)
        EmulationThread.IsBackground = True
        EmulationThread.Start()
    End Sub

    Private Sub LoadBIOSToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles LoadBIOSToolStripMenuItem.Click
        Dim ofd As New OpenFileDialog()
        ofd.Filter = "GBA BIOS|*.bin;*.bios"
        If ofd.ShowDialog() = DialogResult.OK Then
            Emulator.LoadBIOS(ofd.FileName)

        End If
    End Sub

    Private Sub UnloadBIOSToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles UnloadBIOSToolStripMenuItem.Click
        Emulator.ClearBIOS()
        StatusLabelStatus.Text = "BIOS Scaricato - Uso HLE"
    End Sub

    Private Sub LoadROMToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles LoadROMToolStripMenuItem.Click
        Dim ofd As New OpenFileDialog()
        ofd.Filter = "GBA ROMs|*.gba"
        If ofd.ShowDialog() = DialogResult.OK Then OpenCartridge(ofd.FileName)
    End Sub

    ' Menu, trascinamento, recenti e reset usano lo stesso cambio di cartuccia.
    Private Sub OpenCartridge(path As String, Optional remember As Boolean = True)
        Dim wasRunning = EmulationRunning
        Try
            PauseForFileAccess()
            FlushBattery()
            If diagnosticLoopback IsNot Nothing Then
                diagnosticLoopback.Dispose()
                diagnosticLoopback = Nothing
            End If
            Emulator.LoadROM(path)
            CurrentRomPath = ""
            UpdateLoadStatesMenu()
            Try
                Emulator.LoadBattery(IO.Path.ChangeExtension(path, ".sav"))
            Catch
                ' Non permettere all'autosalvataggio di sovrascrivere un file illeggibile.
                Emulator.IsRunning = False
                Throw
            End Try
            CurrentRomPath = path
            UpdateLoadStatesMenu()
            StatusLabelStatus.Text = If(Emulator.UseBIOS, "BIOS", "HLE")
            ResumeEmulation()
            If remember Then AddRecentROM(path)
        Catch ex As Exception
            MessageBox.Show("Apertura ROM: " & ex.Message, "VB-GBA", MessageBoxButtons.OK, MessageBoxIcon.Error)
            If wasRunning Then ResumeEmulation()
        End Try
    End Sub

    Private Sub ExitToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles ExitToolStripMenuItem.Click
        Application.Exit()
    End Sub

    Private Sub DisplayFrame()
        Dim rect As New Rectangle(0, 0, 240, 160)
        Dim data = DisplayBitmap.LockBits(rect, Imaging.ImageLockMode.WriteOnly, DisplayBitmap.PixelFormat)
        Try
            Marshal.Copy(Emulator.FramePixels, 0, data.Scan0, Emulator.FramePixels.Length)
        Finally
            DisplayBitmap.UnlockBits(data)
        End Try
        ScreenBox.Invalidate()
    End Sub

    Private Sub PollGamepad(Optional force As Boolean = False)
        Dim now = Stopwatch.GetTimestamp()
        If Not force AndAlso now < nextGamepadPoll Then Return
        Dim sample As GamepadSample
        If Threading.Volatile.Read(IsAppActive) Then sample = gamepads.Read(0)
        inputTimeline.SetGamepad(CUShort(&H3FFUS Xor sample.PressedKeys()))
        ' Campionamento del controller anche durante l'attesa del frame: non
        ' assegnare sistematicamente a VBlank il momento del pulsante.
        nextGamepadPoll = now + Math.Max(1L, Stopwatch.Frequency \ If(sample.Connected, 250, 4))
    End Sub

    Private Sub EmulationLoop()
        PollGamepad(force:=True)
        inputTimeline.BeginRun()
        Try
            RunFrames()
        Finally
            inputTimeline.EndRun()
        End Try
    End Sub

    Private Sub RunFrames()
        Dim sw As New Stopwatch()
        sw.Start()

        Dim fpsTimer As New Stopwatch()
        fpsTimer.Start()
        Dim frames As Integer = 0
        Dim lastFps As Integer = 0

        Dim cpuTime As New Stopwatch()
        Dim gpuTime As New Stopwatch()
        Dim totalCpuMs As Long = 0
        Dim totalGpuMs As Long = 0
        Dim lastCpuMs As Long = 0
        Dim lastGpuMs As Long = 0

        ' Un frame GBA = 228 scanline x 1232 cicli = 280.896 cicli.
        ' Il failsafe deve essere > 1 frame per permettere al gioco di restare in HALT
        ' (es. aspettando VBlank) senza che il loop esca prematuramente.
        Const GBA_FRAME_CYCLES As Integer = 280896
        Const MAX_FAILSAFE As Integer = GBA_FRAME_CYCLES + 50000 ' ~1.17 frame di margine

        Dim showingStop As Boolean = False
        While EmulationRunning AndAlso Emulator.IsRunning
            Try
                PollGamepad()
                Dim nextInput = If(Emulator.IsStopped, Long.MaxValue, inputTimeline.BeginFrame(Emulator))
                Dim isFF As Boolean = Threading.Volatile.Read(_fastForwardPressed) = 1 AndAlso IsAppActive
                Emulator.FastForwarding = isFF

                Dim cycles As Integer = 0
                Dim frameReady As Boolean = False

                cpuTime.Restart()
                While Not frameReady AndAlso EmulationRunning
                    If Emulator.IsStopped Then
                        cpuTime.Stop()
                        If Not showingStop Then
                            showingStop = True
                            Me.BeginInvoke(Sub()
                                               StatusLabelFPS.Text = "FPS: 0 (STOP)"
                                               StatusLabelCPU.Text = "CPU: STOP"
                                               StatusLabelGPU.Text = "LCD: ultimo frame"
                                           End Sub)
                        End If
                        PollGamepad()
                        If Threading.Interlocked.Exchange(batteryFlushRequested, 0) <> 0 Then Autosave()
                        If Not inputTimeline.PumpStopped(Emulator) Then
                            Threading.Thread.Sleep(4)
                            Continue While
                        End If
                        ' Prima si osserva la richiesta di wake, poi i rilasci già
                        ' in coda. Il primo vero VBlank dopo il risveglio resta visibile.
                        frameReady = Emulator.StepCycle(batchHalt:=True)
                        nextInput = inputTimeline.ApplyDue(Emulator)
                        showingStop = False
                        fpsTimer.Restart()
                        frames = 0
                        totalCpuMs = 0
                        totalGpuMs = 0
                        sw.Restart()
                        cpuTime.Restart()
                        Continue While
                    End If
                    If nextInput <= Emulator.TotalCycles Then nextInput = inputTimeline.ApplyDue(Emulator)
                    Dim limit = If(nextInput = Long.MaxValue, Integer.MaxValue, CInt(nextInput - Emulator.TotalCycles))
                    frameReady = Emulator.StepCycle(batchHalt:=True, haltLimit:=limit)
                    cycles += 1
                    If (cycles And 127) = 0 Then PollGamepad()
                    If cycles > MAX_FAILSAFE Then
                        ' Failsafe: non siamo riusciti a completare un frame in tempo.
                        ' Renderizza comunque quello che abbiamo e vai avanti.
                        Exit While
                    End If
                End While
                cpuTime.Stop()
                If Not EmulationRunning Then Exit While
                totalCpuMs += cpuTime.ElapsedMilliseconds

                If frameReady Then
                    If Threading.Interlocked.Exchange(batteryFlushRequested, 0) <> 0 Then Autosave()
                    Dim skipFrame As Boolean = False
                    If isFF Then
                        Dim mult = ConfigManager.CurrentConfig.FastForwardMultiplier
                        If mult = 0 OrElse mult >= 10 Then
                            skipFrame = (frames Mod 10 <> 0) ' Salta 9 frame su 10
                        ElseIf mult > 1 Then
                            skipFrame = (frames Mod mult <> 0)
                        Else
                            skipFrame = (frames Mod 4 <> 0)
                        End If
                    End If

                    If Not skipFrame Then
                        gpuTime.Restart()
                        Emulator.RenderFrame()
                        gpuTime.Stop()
                        totalGpuMs += gpuTime.ElapsedMilliseconds

                        Me.BeginInvoke(Sub()
                                           DisplayFrame()
                                           StatusLabelFPS.Text = $"FPS: {lastFps}"
                                           StatusLabelCPU.Text = $"CPU: {lastCpuMs}ms"
                                           StatusLabelGPU.Text = $"GPU: {lastGpuMs}ms"
                                       End Sub)
                    End If
                End If

                frames += 1
                If fpsTimer.ElapsedMilliseconds >= 1000 Then
                    lastFps = frames
                    lastCpuMs = totalCpuMs
                    lastGpuMs = totalGpuMs
                    frames = 0
                    totalCpuMs = 0
                    totalGpuMs = 0
                    fpsTimer.Restart()
                End If

                Dim targetMs As Double = 16.74 ' Default ~59.7 FPS
                isFF = Threading.Volatile.Read(_fastForwardPressed) = 1 AndAlso IsAppActive

                If isFF AndAlso ConfigManager.CurrentConfig.KeyFastForward <> 0 Then
                    Dim mult = ConfigManager.CurrentConfig.FastForwardMultiplier
                    If mult = 0 Then
                        targetMs = 0 ' Uncapped
                    Else
                        targetMs = 16.74 / mult
                    End If
                Else
                    ' Audio Sync: Dynamic Rate Control
                    ' Moduliamo leggermente la velocità dell'emulatore per mantenere il buffer audio stabile
                    ' evitando pause brutali che dimezzerebbero gli FPS.
                    If Emulator.APU IsNot Nothing AndAlso Emulator.APU.WaveProvider IsNot Nothing Then
                        Dim buffered = Emulator.APU.WaveProvider.BufferedBytes
                        If buffered > 44000 Then
                            targetMs = 17.5 ' Rallenta (buffer > ~250ms)
                        ElseIf buffered < 20000 Then
                            targetMs = 16.0 ' Accelera (buffer < ~110ms)
                        End If
                    End If
                End If

                Dim targetTicks As Long = CLng((Stopwatch.Frequency * targetMs) / 1000)

                If targetMs > 0 Then
                    While sw.ElapsedTicks < targetTicks
                        PollGamepad()
                        Dim msLeft = (targetTicks - sw.ElapsedTicks) * 1000 \ Stopwatch.Frequency
                        If msLeft > 5 Then
                            Threading.Thread.Sleep(0) ' Cede solo il time-slice
                        Else
                            Threading.Thread.SpinWait(100) ' Attesa attiva finale
                        End If
                    End While
                End If
                sw.Restart()

            Catch ex As Exception
                EmulationRunning = False
                Me.BeginInvoke(Sub()
                                   MessageBox.Show("Crash emulatore: " & ex.Message & vbCrLf & ex.StackTrace,
                                                   "Crash", MessageBoxButtons.OK, MessageBoxIcon.Error)
                               End Sub)
            End Try
        End While
    End Sub

    ' Aggiungi questa funzione per disegnare il rumore
    Private Sub DrawNoise()
        ' Creiamo una bitmap 240x160 (Risoluzione GBA)
        Dim bmp As New Bitmap(240, 160)
        Dim rnd As New Random()

        ' Blocchiamo i bit per velocità (metodo lento ma sicuro per ora)
        ' NOTA: In futuro useremo LockBits per prestazioni vere, questo è solo un test.
        For y As Integer = 0 To 159 Step 4 ' Saltiamo pixel per fare prima
            For x As Integer = 0 To 239 Step 4
                Dim gray As Integer = rnd.Next(0, 256)
                Dim color As Color = Color.FromArgb(gray, gray, gray)
                ' Disegniamo un quadratino
                bmp.SetPixel(x, y, color)
            Next
        Next

        ' Assegniamo l'immagine al box
        If ScreenBox.Image IsNot Nothing Then ScreenBox.Image.Dispose()
        ScreenBox.Image = bmp
    End Sub

    Private Function KeyMask(key As Integer) As UShort
        Dim mask As UShort = 0
        Dim cfg = ConfigManager.CurrentConfig
        If key = cfg.KeyA Then mask = mask Or 1US
        If key = cfg.KeyB Then mask = mask Or 2US
        If key = cfg.KeySelect Then mask = mask Or 4US
        If key = cfg.KeyStart Then mask = mask Or 8US
        If key = cfg.KeyRight Then mask = mask Or 16US
        If key = cfg.KeyLeft Then mask = mask Or 32US
        If key = cfg.KeyUp Then mask = mask Or 64US
        If key = cfg.KeyDown Then mask = mask Or 128US
        If key = cfg.KeyR Then mask = mask Or 256US
        If key = cfg.KeyL Then mask = mask Or 512US
        Return mask
    End Function

    Private Sub Form1_KeyDown(sender As Object, e As KeyEventArgs) Handles MyBase.KeyDown
        Dim key = CInt(e.KeyCode)
        KeyboardState = KeyboardState And Not KeyMask(key)
        inputTimeline.SetKeyboard(KeyboardState)
        If key = ConfigManager.CurrentConfig.KeyFastForward Then Threading.Interlocked.Exchange(_fastForwardPressed, 1)
    End Sub

    Private Sub Form1_KeyUp(sender As Object, e As KeyEventArgs) Handles MyBase.KeyUp
        Dim key = CInt(e.KeyCode)
        KeyboardState = KeyboardState Or KeyMask(key)
        inputTimeline.SetKeyboard(KeyboardState)
        If key = ConfigManager.CurrentConfig.KeyFastForward Then Threading.Interlocked.Exchange(_fastForwardPressed, 0)
    End Sub

    Private Sub ReleaseInput()
        KeyboardState = &H3FFUS
        inputTimeline.SetKeyboard(KeyboardState)
        inputTimeline.SetGamepad(&H3FFUS)
        Threading.Interlocked.Exchange(_fastForwardPressed, 0)
    End Sub

    Private Sub PauseResumeToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles PauseResumeToolStripMenuItem.Click
        If EmulationRunning Then
            PauseEmulation()
        ElseIf Emulator.IsRunning Then
            ResumeEmulation()
        End If
    End Sub

    Private Sub ResetToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles ResetToolStripMenuItem.Click
        If CurrentRomPath <> "" Then OpenCartridge(CurrentRomPath, remember:=False)
    End Sub

    Private Sub ControlsToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles ControlsToolStripMenuItem.Click
        Dim frm As New SettingsForm(Me) With {.Icon = WindowIcon("Settings")}
        frm.ShowDialog()
    End Sub

    Public Sub ApplySettings()
        ReleaseInput()
        SetWindowScale(ConfigManager.CurrentConfig.WindowScale)
        ScreenBox.Invalidate() ' Forza il ridisegno per applicare il filtro bilineare se cambiato
        If Emulator.APU IsNot Nothing Then
            Emulator.APU.MasterVolume = ConfigManager.CurrentConfig.Volume
            If Not ConfigManager.CurrentConfig.EnableAudio Then
                Emulator.APU.MasterVolume = 0.0F
            End If
        End If
    End Sub

    Private Sub ScreenBox_Paint(sender As Object, e As PaintEventArgs) Handles ScreenBox.Paint
        If Not ConfigManager.CurrentConfig.EnableBilinearFiltering Then
            e.Graphics.InterpolationMode = Drawing2D.InterpolationMode.NearestNeighbor
            e.Graphics.PixelOffsetMode = Drawing2D.PixelOffsetMode.Half
        Else
            e.Graphics.InterpolationMode = Drawing2D.InterpolationMode.Bilinear
            e.Graphics.PixelOffsetMode = Drawing2D.PixelOffsetMode.Default
        End If
        If DisplayBitmap IsNot Nothing Then
            e.Graphics.DrawImage(DisplayBitmap, ScreenBox.ClientRectangle)
        End If
    End Sub

    Private Sub SetWindowScale(scale As Integer)
        Dim targetWidth As Integer = 240 * scale
        Dim targetHeight As Integer = 160 * scale
        Me.ClientSize = New Size(targetWidth, targetHeight + MenuStrip1.Height + StatusStrip1.Height)
    End Sub

    Private Sub Size1xToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles Size1xToolStripMenuItem.Click
        SetWindowScale(1)
    End Sub
    Private Sub Size2xToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles Size2xToolStripMenuItem.Click
        SetWindowScale(2)
    End Sub
    Private Sub Size3xToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles Size3xToolStripMenuItem.Click
        SetWindowScale(3)
    End Sub
    Private Sub Size4xToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles Size4xToolStripMenuItem.Click
        SetWindowScale(4)
    End Sub

    Private Sub Form1_DragEnter(sender As Object, e As DragEventArgs) Handles MyBase.DragEnter, ScreenBox.DragEnter
        If e.Data.GetDataPresent(DataFormats.FileDrop) Then
            e.Effect = DragDropEffects.Copy
        Else
            e.Effect = DragDropEffects.None
        End If
    End Sub

    Private Sub Form1_DragDrop(sender As Object, e As DragEventArgs) Handles MyBase.DragDrop, ScreenBox.DragDrop
        Dim files As String() = CType(e.Data.GetData(DataFormats.FileDrop), String())
        If files.Length > 0 Then
            Dim ext As String = System.IO.Path.GetExtension(files(0)).ToLower()
            If ext = ".gba" Then
                OpenCartridge(files(0))
            ElseIf IsLinkCheckpoint(files(0)) Then
                ShowCartridgeTool(files(0), CartridgePanel.Checkpoint)
            ElseIf ext = ".bin" OrElse ext = ".bios" Then
                Emulator.LoadBIOS(files(0))
                StatusLabelStatus.Text = "BIOS Caricato"
            End If
        End If
    End Sub

    Private Sub Form1_Deactivate(sender As Object, e As EventArgs) Handles Me.Deactivate
        IsAppActive = False
        ReleaseInput()
        WasRunningBeforeDeactivate = EmulationRunning
        If EmulationRunning AndAlso ConfigManager.CurrentConfig.PauseOnDefocus Then
            PauseEmulation()
            If Emulator.APU IsNot Nothing Then
                Emulator.APU.StopAudio()
            End If
        End If
    End Sub

    Private Sub Form1_Activated(sender As Object, e As EventArgs) Handles Me.Activated
        IsAppActive = True
        If WasRunningBeforeDeactivate AndAlso Not EmulationRunning AndAlso ConfigManager.CurrentConfig.PauseOnDefocus Then
            ResumeEmulation()
            If Emulator.APU IsNot Nothing Then
                Emulator.APU.ResumeAudio()
            End If
        End If
    End Sub

    Private Sub LoadRecentROMs()
        If System.IO.File.Exists(RecentROMsFile) Then
            RecentROMs.AddRange(System.IO.File.ReadAllLines(RecentROMsFile))
            ' Rimuovi duplicati o file non più esistenti
            RecentROMs = RecentROMs.Where(Function(s) Not String.IsNullOrWhiteSpace(s) AndAlso System.IO.File.Exists(s)).Distinct().ToList()
        End If
        UpdateRecentROMsMenu()
    End Sub

    Private Sub SaveRecentROMs()
        System.IO.File.WriteAllLines(RecentROMsFile, RecentROMs.ToArray())
    End Sub

    Private Sub AddRecentROM(path As String)
        If RecentROMs.Contains(path) Then
            RecentROMs.Remove(path)
        End If
        RecentROMs.Insert(0, path)
        If RecentROMs.Count > 10 Then
            RecentROMs.RemoveAt(RecentROMs.Count - 1)
        End If
        SaveRecentROMs()
        UpdateRecentROMsMenu()
    End Sub

    Private Sub UpdateRecentROMsMenu()
        RecentROMsToolStripMenuItem.DropDownItems.Clear()
        If RecentROMs.Count = 0 Then
            Dim emptyItem As New ToolStripMenuItem("(Nessuna)")
            emptyItem.Enabled = False
            RecentROMsToolStripMenuItem.DropDownItems.Add(emptyItem)
        Else
            For Each rom In RecentROMs
                Dim romPath As String = rom ' Copia locale per la lambda
                Dim item As New ToolStripMenuItem(System.IO.Path.GetFileName(romPath))
                item.ToolTipText = romPath
                AddHandler item.Click, Sub(s, e) OpenCartridge(romPath)
                RecentROMsToolStripMenuItem.DropDownItems.Add(item)
            Next
        End If
    End Sub

    Private Sub SaveTimer_Tick(sender As Object, e As EventArgs) Handles SaveTimer.Tick
        If CurrentRomPath = "" Then Return
        ' La SRAM è aggiornata dal thread della CPU. Copiarla solo tra due frame
        ' o quando il thread si è effettivamente fermato.
        If EmulationRunning Then
            Threading.Interlocked.Exchange(batteryFlushRequested, 1)
        ElseIf EmulationThread Is Nothing OrElse Not EmulationThread.IsAlive Then
            Autosave()
        End If
    End Sub

    Private Sub Autosave()
        If Not Emulator.BatteryModified OrElse CurrentRomPath = "" Then Return
        Dim message As String
        Try
            FlushBattery()
            message = "Progressi salvati"
        Catch ex As Exception
            ' BatteryModified resta attivo: il prossimo intervallo riproverà la scrittura.
            message = "Salvataggio non riuscito: " & ex.Message
        End Try
        Dim path = CurrentRomPath
        BeginInvoke(Sub()
                        If CurrentRomPath = path Then StatusLabelStatus.Text = message
                    End Sub)
    End Sub

    Private Sub Form1_FormClosing(sender As Object, e As FormClosingEventArgs) Handles Me.FormClosing
        Dim wasRunning = EmulationRunning
        Try
            PauseForFileAccess()
            FlushBattery()
        Catch ex As Exception
            Dim question = ex.Message & vbCrLf & "Uscire senza salvare gli ultimi progressi?"
            If MessageBox.Show(question, "VB-GBA", MessageBoxButtons.YesNo, MessageBoxIcon.Warning,
                               MessageBoxDefaultButton.Button2) <> DialogResult.Yes Then
                e.Cancel = True
                If wasRunning Then ResumeEmulation()
                Return
            End If
        End Try
        SaveTimer.Stop()
        If Emulator.APU IsNot Nothing Then Emulator.APU.StopAudio()
    End Sub

    Private Sub OptionsToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles OptionsToolStripMenuItem.Click

    End Sub

    Private Sub CPUDebuggerToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles CPUDebuggerToolStripMenuItem.Click
        Dim frm As New DebuggerForm(Emulator, Me) With {.Icon = WindowIcon("Debugger")}
        frm.Show()
    End Sub

    Private Sub MemoryViewerToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles MemoryViewerToolStripMenuItem.Click
        Dim frm As New MemoryViewerForm(Emulator) With {.Icon = WindowIcon("MemoryViewer")}
        frm.Show()
    End Sub

    Private Sub IORegistersToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles IORegistersToolStripMenuItem.Click
        Dim frm As New IORegistersForm(Emulator) With {.Icon = WindowIcon("IORegisters")}
        frm.Show()
    End Sub

    Private Sub VRAMOAMViewerToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles VRAMOAMViewerToolStripMenuItem.Click
        Dim frm As New VRAMViewerForm(Emulator, Me) With {.Icon = WindowIcon("VRAMViewer")}
        frm.Show()
    End Sub

    Private Sub OAMAttributesViewerToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles OAMAttributesViewerToolStripMenuItem.Click
        Dim frm As New OAMAttributesViewerForm(Emulator, Me) With {.Icon = WindowIcon("OAMAttributesViewer")}
        frm.Show()
    End Sub

    Private Sub APUDebuggerToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles APUDebuggerToolStripMenuItem.Click
        Dim frm As New APUViewerForm(Emulator, Me) With {.Icon = WindowIcon("APUViewer")}
        frm.Show()
    End Sub

    Private Sub APUOscilloscopeToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles APUOscilloscopeToolStripMenuItem.Click
        Dim frm As New APUOscilloscopeForm(Emulator) With {.Icon = WindowIcon("APUOscilloscope")}
        frm.Show()
    End Sub

    Private Sub TilemapViewerToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles TilemapViewerToolStripMenuItem.Click
        Dim frm As New TilemapViewerForm(Emulator, Me) With {.Icon = WindowIcon("TilemapViewer")}
        frm.Show()
    End Sub

    Private Sub DisplayBlendingViewerToolStripMenuItem_Click(sender As Object, e As EventArgs) Handles DisplayBlendingViewerToolStripMenuItem.Click
        Dim frm As New DisplayControlViewerForm(Emulator, Me) With {.Icon = WindowIcon("DisplayControlViewer")}
        frm.Show()
    End Sub

    Private Sub SaveStateManagerToolStripMenuItem_Click_1(sender As Object, e As EventArgs) Handles SaveStateManagerToolStripMenuItem.Click
        Dim frm As New SaveStateManagerForm(CurrentRomPath, Me) With {.Icon = WindowIcon("SaveStateManager")}
        frm.Show()
    End Sub
End Class