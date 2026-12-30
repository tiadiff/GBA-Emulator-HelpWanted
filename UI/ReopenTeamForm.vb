Imports System.IO
Imports System.Threading
Imports System.Threading.Tasks
Imports Exchange = WinFormsApp1.GBACore.CartridgeExchange

' The search runs off the UI thread. Only an explicit Play boots cartridges;
' the verified archive is checked again with the game's actual lease and ROMs.
Friend NotInheritable Class ReopenTeamForm
    Inherits Form

    Private ReadOnly startArchive, startFolder As String
    Private archive As Exchange
    Private plan As Exchange.RomMatches
    Private operation As CancellationTokenSource
    Private closePending As Boolean
    Private biosPath As String
    Private ReadOnly openArchive As Button = ActionButton("Apri archivio…")
    Private ReadOnly openFolder As Button = ActionButton("Cartella ROM…")
    Private ReadOnly search As Button = ActionButton("Cerca ROM")
    Private ReadOnly cancel As Button = ActionButton("Annulla ricerca")
    Private ReadOnly launch As Button = ActionButton("Avvia squadra")
    Private ReadOnly biosButton As Button = ActionButton("Scegli BIOS…")
    Private ReadOnly hleButton As Button = ActionButton("Usa HLE")
    Private ReadOnly archiveLabel As Label = Caption("Nessun archivio aperto")
    Private ReadOnly library As New TextBox With {.Dock = DockStyle.Fill, .AccessibleName = "Percorso cartella ROM"}
    Private ReadOnly recurse As New CheckBox With {.Text = "Includi sottocartelle", .Checked = True, .AutoSize = True}
    Private ReadOnly transport As New ComboBox With {.DropDownStyle = ComboBoxStyle.DropDownList, .Dock = DockStyle.Fill, .AccessibleName = "Cavo locale"}
    Private ReadOnly firmware As Label = Caption("HLE · nessun BIOS richiesto")
    Private ReadOnly message As Label = Caption("")
    Private ReadOnly expected(3), located(3) As Label
    Private ReadOnly tips As New ToolTip()
    Private Shared ReadOnly Blue As Color = Color.FromArgb(136, 221, 239)
    Private Shared ReadOnly Gold As Color = Color.FromArgb(251, 204, 128)
    Private Shared ReadOnly Green As Color = Color.FromArgb(145, 224, 172)

    Public Sub New(Optional bank As String = Nothing, Optional folder As String = Nothing)
        startArchive = bank
        startFolder = folder
        Text = "VB-GBA | Riapri squadra salvata"
        ClientSize = New Size(942, 504)
        MinimumSize = New Size(755, 500)
        StartPosition = FormStartPosition.CenterScreen
        AutoScaleMode = AutoScaleMode.Dpi
        BackColor = Color.FromArgb(21, 27, 36)
        ForeColor = Color.WhiteSmoke
        Dim page As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 9, .Padding = New Padding(12)}
        page.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        For Each h As Integer In {32, 40, 40, 30}
            page.RowStyles.Add(New RowStyle(SizeType.Absolute, h))
        Next
        page.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        For Each h As Integer In {38, 38, 42, 54}
            page.RowStyles.Add(New RowStyle(SizeType.Absolute, h))
        Next
        Controls.Add(page)
        Dim title = Caption("VB-GBA   /   RIAPRI SQUADRA SALVATA")
        title.ForeColor = Blue
        page.Controls.Add(title, 0, 0)
        page.Controls.Add(Line(openArchive, archiveLabel), 0, 1)
        page.Controls.Add(Line(openFolder, library), 0, 2)
        page.Controls.Add(recurse, 0, 3)

        Dim table As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 5, .BackColor = Color.FromArgb(32, 40, 51), .Padding = New Padding(8, 2, 8, 2)}
        table.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 224))
        table.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        table.RowStyles.Add(New RowStyle(SizeType.Absolute, 25))
        Dim heading = Caption("POSTO   /   ROM ATTESA")
        heading.ForeColor = Gold
        table.Controls.Add(heading, 0, 0)
        Dim filesHeading = Caption("FILE CORRISPONDENTE   /   NELLA CARTELLA SCELTA")
        filesHeading.ForeColor = Gold
        table.Controls.Add(filesHeading, 1, 0)
        For i = 0 To 3
            table.RowStyles.Add(New RowStyle(SizeType.Percent, 25))
            expected(i) = Caption("")
            located(i) = Caption("")
            table.Controls.Add(expected(i), 0, i + 1)
            table.Controls.Add(located(i), 1, i + 1)
        Next
        page.Controls.Add(table, 0, 4)
        page.Controls.Add(Line(Caption("Cavo all'avvio"), transport), 0, 5)
        Dim biosRow As New TableLayoutPanel With {.ColumnCount = 3, .RowCount = 1, .Dock = DockStyle.Fill}
        biosRow.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 155))
        biosRow.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 100))
        biosRow.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        biosRow.Controls.Add(biosButton, 0, 0)
        biosRow.Controls.Add(hleButton, 1, 0)
        biosRow.Controls.Add(firmware, 2, 0)
        page.Controls.Add(biosRow, 0, 6)
        Dim actions As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 3, .RowCount = 1}
        For i = 0 To 2
            actions.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F / 3))
        Next
        actions.Controls.Add(search, 0, 0)
        actions.Controls.Add(cancel, 1, 0)
        actions.Controls.Add(launch, 2, 0)
        page.Controls.Add(actions, 0, 7)
        message.AccessibleName = "Esito ricerca squadra"
        page.Controls.Add(message, 0, 8)
        AddHandler openArchive.Click, Sub() PickArchive()
        AddHandler openFolder.Click, Sub() PickFolder()
        AddHandler library.TextChanged, Sub() InvalidatePlan()
        AddHandler recurse.CheckedChanged, Sub() InvalidatePlan()
        AddHandler biosButton.Click, Sub() PickBios()
        AddHandler hleButton.Click, Sub() SetBios(Nothing)
        AddHandler cancel.Click, Sub() operation?.Cancel()
        AddHandler search.Click, AddressOf SearchClick
        AddHandler launch.Click, AddressOf PlayClick
        UpdateTransports()
        DrawSeats()
        Gate()
        Report("Apri un archivio progressi chiuso e scegli dove cercare le ROM. La ricerca non avvia giochi.")
    End Sub

    Private Shared Function Caption(value As String) As Label
        Return New Label With {.Text = value, .Dock = DockStyle.Fill, .TextAlign = ContentAlignment.MiddleLeft, .UseMnemonic = False, .AutoEllipsis = True}
    End Function

    Private Shared Function ActionButton(value As String) As Button
        Return New Button With {.Text = value, .Dock = DockStyle.Fill, .UseVisualStyleBackColor = True, .ForeColor = SystemColors.ControlText}
    End Function

    Private Shared Function Line(first As Control, second As Control) As TableLayoutPanel
        Dim row As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1}
        row.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 155))
        row.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        row.Controls.Add(first, 0, 0)
        row.Controls.Add(second, 1, 0)
        Return row
    End Function

    Private Sub Report(value As String, Optional warn As Boolean = False)
        message.Text = value
        message.ForeColor = If(warn, Gold, ForeColor)
        tips.SetToolTip(message, value)
    End Sub

    Private Sub Gate()
        Dim idle = operation Is Nothing
        openArchive.Enabled = idle
        openFolder.Enabled = idle
        library.Enabled = idle
        recurse.Enabled = idle
        search.Enabled = idle AndAlso archive IsNot Nothing AndAlso Not String.IsNullOrWhiteSpace(library.Text)
        launch.Enabled = idle AndAlso plan IsNot Nothing AndAlso plan.Complete
        cancel.Enabled = Not idle
        transport.Enabled = idle AndAlso archive IsNot Nothing AndAlso archive.SeatCount = 2
        biosButton.Enabled = idle
        hleButton.Enabled = idle AndAlso biosPath IsNot Nothing
    End Sub

    Private Sub DrawSeats()
        For i = 0 To 3
            Dim used = archive IsNot Nothing AndAlso i < archive.SeatCount
            Dim info = If(used, archive.Describe(i + 1), Nothing)
            expected(i).Text = If(used, $"P{i + 1}   ·   {info.RomSha256.Substring(0, 12)}…", $"P{i + 1}   ·   non collegato")
            tips.SetToolTip(expected(i), If(used, info.RomSha256, Nothing))
            Dim found = If(used AndAlso plan IsNot Nothing, plan.PathForSeat(i + 1), Nothing)
            If found IsNot Nothing Then
                located(i).Text = Path.GetRelativePath(plan.LibraryFolder, found)
                located(i).ForeColor = Green
            Else
                located(i).Text = If(Not used, "—", If(plan Is Nothing, "Da cercare", "ROM mancante"))
                located(i).ForeColor = If(used AndAlso plan IsNot Nothing, Gold, ForeColor)
            End If
            tips.SetToolTip(located(i), found)
        Next
    End Sub

    Private Sub InvalidatePlan()
        plan = Nothing
        DrawSeats()
        Gate()
        If archive IsNot Nothing Then Report("Premi Cerca ROM per controllare la cartella selezionata.")
    End Sub

    Private Sub UpdateTransports()
        transport.Items.Clear()
        transport.Items.Add("Multiplayer a 16 bit")
        If archive IsNot Nothing AndAlso archive.SeatCount = 2 Then
            transport.Items.Add("Seriale normale a 8/32 bit")
            transport.Items.Add("UART locale")
        End If
        transport.SelectedIndex = 0
    End Sub

    Private Function LoadArchive(value As String) As Boolean
        plan = Nothing
        archive = Nothing
        Try
            archive = Exchange.OpenArchive(value)
            archiveLabel.Text = $"{Path.GetFileName(value)}   ·   {archive.SeatCount} posti   ·   progressi di cartuccia"
            tips.SetToolTip(archiveLabel, archive.ArchivePath)
            Report("Archivio verificato. Scegli la cartella di ROM e premi Cerca ROM.")
            Return True
        Catch ex As Exception
            archiveLabel.Text = "Archivio non aperto"
            tips.SetToolTip(archiveLabel, Nothing)
            Report(ex.Message, True)
            Return False
        Finally
            UpdateTransports()
            DrawSeats()
            Gate()
        End Try
    End Function

    Private Sub PickArchive()
        Using picker As New OpenFileDialog With {.Title = "Apri una squadra salvata", .Filter = "Progressi multiplayer (*.gbacarts)|*.gbacarts", .RestoreDirectory = True}
            If archive IsNot Nothing Then picker.InitialDirectory = Path.GetDirectoryName(archive.ArchivePath)
            If picker.ShowDialog(Me) = DialogResult.OK Then LoadArchive(picker.FileName)
        End Using
    End Sub

    Private Sub PickFolder()
        Using picker As New FolderBrowserDialog With {.Description = "Cartella in cui cercare le ROM della squadra", .UseDescriptionForTitle = True, .ShowNewFolderButton = False}
            If Directory.Exists(library.Text) Then picker.SelectedPath = library.Text
            If picker.ShowDialog(Me) = DialogResult.OK Then library.Text = picker.SelectedPath
        End Using
    End Sub

    Private Sub SetBios(path As String)
        biosPath = path
        firmware.Text = If(path Is Nothing, "HLE · nessun BIOS richiesto", "BIOS locale: " & IO.Path.GetFileName(path))
        Gate()
    End Sub

    Private Sub PickBios()
        Using picker As New OpenFileDialog With {.Title = "Seleziona il tuo BIOS GBA da 16 KiB", .Filter = "GBA BIOS|*.bin;*.bios|Tutti i file|*.*", .RestoreDirectory = True}
            If picker.ShowDialog(Me) <> DialogResult.OK Then Return
            Try
                If New FileInfo(picker.FileName).Length <> 16384 Then Throw New InvalidDataException("Il BIOS deve contenere 16 KiB.")
                SetBios(picker.FileName)
            Catch ex As Exception
                Report(ex.Message, True)
            End Try
        End Using
    End Sub

    Protected Overrides Async Sub OnShown(e As EventArgs)
        MyBase.OnShown(e)
        If startFolder IsNot Nothing Then library.Text = startFolder
        If startArchive IsNot Nothing AndAlso LoadArchive(startArchive) AndAlso startFolder IsNot Nothing Then Await ScanAsync()
    End Sub

    Private Async Sub SearchClick(sender As Object, e As EventArgs)
        Await ScanAsync()
    End Sub

    Private Function BeginOperation() As CancellationTokenSource
        operation = New CancellationTokenSource()
        Gate()
        Return operation
    End Function

    Private Sub EndOperation(source As CancellationTokenSource)
        operation = Nothing
        source.Dispose()
        If IsDisposed OrElse Disposing Then Return
        Gate()
        If closePending Then BeginInvoke(New Action(AddressOf Close))
    End Sub

    Private Async Function ScanAsync() As Task
        If operation IsNot Nothing OrElse archive Is Nothing Then Return
        Dim snapshot = archive, folder = library.Text.Trim(), includeChildren = recurse.Checked
        plan = Nothing
        DrawSeats()
        Dim job = BeginOperation()
        Report("Ricerca in corso…")
        Try
            Dim progress As New Progress(Of Exchange.RomScanProgress)(Sub(p)
                If Not Object.ReferenceEquals(operation, job) OrElse job.IsCancellationRequested OrElse IsDisposed Then Return
                Report($"Ricerca: {p.Folders} cartelle   ·   {p.Hashed} file letti   ·   {p.Found}/{p.Needed} ROM distinte")
            End Sub)
            Dim found = Await Task.Run(Function() snapshot.FindTeamRoms(folder, includeChildren, job.Token, progress), job.Token)
            job.Token.ThrowIfCancellationRequested()
            plan = found
            Dim s = found.Summary
            Dim headline = If(found.Complete, "Squadra pronta.", "Squadra incompleta: avvio bloccato.")
            Report($"{headline}   ROM distinte: {s.Found}/{s.Needed}.   File verificati: {s.Hashed}; elementi saltati: {s.Skipped}.", Not found.Complete)
        Catch ex As OperationCanceledException
            Report("Ricerca annullata. Nessun gioco avviato e nessun archivio modificato.")
        Catch ex As Exception
            Report("Ricerca non completata: " & ex.Message, True)
        Finally
            DrawSeats()
            EndOperation(job)
        End Try
    End Function

    Private Async Sub PlayClick(sender As Object, e As EventArgs)
        If operation IsNot Nothing OrElse plan Is Nothing OrElse Not plan.Complete Then Return
        Dim selected = plan
        Dim kind = CType(transport.SelectedIndex + 1, GBACore.LocalCableKind)
        Dim job = BeginOperation()
        Try
            Report("Verifica finale delle ROM e dell'archivio…")
            Dim paths = Await Task.Run(Function() selected.PathsForLaunch(job.Token), job.Token)
            job.Token.ThrowIfCancellationRequested()
            ' The file may have changed after scanning. Boot hashes the loaded bytes,
            ' and the link window revalidates and leases the exact battery archive.
            Using game As New LocalLinkForm(paths, biosPath, kind, verifiedArchive:=selected.Archive)
                game.Icon = Me.Icon
                game.ShowDialog(Me)
                archive = game.LastCommittedTeam
            End Using
            Report("Sessione chiusa. Ripeti la ricerca per riaprire i progressi aggiornati.")
        Catch ex As OperationCanceledException
            Report("Avvio annullato.")
        Catch ex As Exception
            Report("Avvio non eseguito: " & ex.Message, True)
        Finally
            plan = Nothing
            DrawSeats()
            EndOperation(job)
        End Try
    End Sub

    Protected Overrides Sub OnFormClosing(e As FormClosingEventArgs)
        If operation IsNot Nothing Then
            closePending = True
            operation.Cancel()
            e.Cancel = True
        End If
        MyBase.OnFormClosing(e)
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then
            If operation IsNot Nothing Then operation.Cancel()
            tips.Dispose()
        End If
        MyBase.Dispose(disposing)
    End Sub
End Class
