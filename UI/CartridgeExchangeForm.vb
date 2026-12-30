Imports System.IO
Imports Exchange = WinFormsApp1.GBACore.CartridgeExchange

' Offline editor: no live emulation and no access to a game's normal save paths.
Friend NotInheritable Class CartridgeExchangeForm
    Inherits Form

    Private ReadOnly startPath As String
    Private model As Exchange
    Private seat As Integer
    Private rom, donor, lastCopy As String
    Private ReadOnly tips As New ToolTip()
    Private ReadOnly seats As New FlowLayoutPanel With {.Dock = DockStyle.Fill, .WrapContents = False}
    Private ReadOnly archiveLabel, seatLabel, romLabel, donorLabel As New Label()
    Private ReadOnly browseRom As Button = MakeButton("Verifica ROM…")
    Private ReadOnly browseDonor As Button = MakeButton("Scegli salvataggio…")
    Private ReadOnly importButton As Button = MakeButton("Crea copia dell'archivio…")
    Private ReadOnly exportButton As Button = MakeButton("Esporta posto")
    Private ReadOnly chooseParent As Button = MakeButton("Scegli cartella superiore…")
    Private ReadOnly openCopy As Button = MakeButton("Apri copia creata")
    Private ReadOnly destination As New TextBox With {.Dock = DockStyle.Fill, .AccessibleName = "Nuova cartella di esportazione"}
    Private ReadOnly result As New TextBox With {
        .Dock = DockStyle.Fill, .Multiline = True, .ReadOnly = True, .ScrollBars = ScrollBars.Vertical,
        .AccessibleName = "Esito del trasferimento", .BackColor = Color.FromArgb(27, 35, 46), .ForeColor = Color.WhiteSmoke
    }
    Private Shared ReadOnly Accent As Color = Color.FromArgb(131, 218, 235)

    Public Sub New(Optional archive As String = Nothing)
        startPath = archive
        Text = "VB-GBA | Scambio salvataggi"
        StartPosition = FormStartPosition.CenterScreen
        ClientSize = New Size(882, 562)
        MinimumSize = New Size(795, 588)
        BackColor = Color.FromArgb(22, 28, 38)
        ForeColor = Color.WhiteSmoke
        AutoScaleMode = AutoScaleMode.Dpi
        Dim layout As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 7, .Padding = New Padding(12)}
        layout.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        For Each height As Integer In {36, 39, 42, 41, 40}
            layout.RowStyles.Add(New RowStyle(SizeType.Absolute, height))
        Next
        layout.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        layout.RowStyles.Add(New RowStyle(SizeType.Absolute, 74))
        Controls.Add(layout)
        layout.Controls.Add(Caption("VB-GBA   /   SCAMBIO SALVATAGGI DI CARTUCCIA", Accent), 0, 0)
        Dim browseBank = MakeButton("Apri archivio…")
        AddHandler browseBank.Click, Sub() Guarded(AddressOf PickBank)
        layout.Controls.Add(Line(browseBank, archiveLabel), 0, 1)
        layout.Controls.Add(seats, 0, 2)
        PrepareLabel(seatLabel, Accent)
        layout.Controls.Add(seatLabel, 0, 3)
        AddHandler browseRom.Click, Sub() Guarded(AddressOf PickRom)
        layout.Controls.Add(Line(browseRom, romLabel), 0, 4)

        Dim cards As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1}
        cards.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
        cards.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 50))
        layout.Controls.Add(cards, 0, 5)
        Dim left = Card("IMPORTA   /   SINGOLO → POSTO", Accent)
        left.Controls.Add(Caption("Scegli il file del gioco giusto: un salvataggio grezzo non identifica la ROM.", ForeColor), 0, 1)
        left.Controls.Add(browseDonor, 0, 2)
        PrepareLabel(donorLabel, ForeColor)
        left.Controls.Add(donorLabel, 0, 3)
        left.Controls.Add(importButton, 0, 4)
        cards.Controls.Add(left, 0, 0)
        Dim right = Card("ESPORTA   /   POSTO → SINGOLO", Color.FromArgb(250, 196, 115))
        right.Controls.Add(Caption("Percorso di una cartella nuova. I file prenderanno il nome della ROM verificata.", ForeColor), 0, 1)
        right.Controls.Add(destination, 0, 2)
        right.Controls.Add(chooseParent, 0, 3)
        right.Controls.Add(exportButton, 0, 4)
        cards.Controls.Add(right, 1, 0)
        AddHandler browseDonor.Click, Sub() Guarded(AddressOf PickDonor)
        AddHandler importButton.Click, Sub() Guarded(AddressOf ImportCopy)
        AddHandler chooseParent.Click, Sub() Guarded(AddressOf PickParent)
        AddHandler exportButton.Click, Sub() Guarded(AddressOf ExportCopy)
        AddHandler destination.TextChanged, Sub() ShowState()
        Dim footer As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1}
        footer.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        footer.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 152))
        footer.Controls.Add(result, 0, 0)
        footer.Controls.Add(openCopy, 1, 0)
        AddHandler openCopy.Click, Sub() Guarded(Sub() LoadBank(lastCopy, seat))
        layout.Controls.Add(footer, 0, 6)
        ShowState()
        Report("Chiudi la sessione multiplayer e apri il suo archivio. Gli originali non verranno sostituiti.")
    End Sub

    Private Shared Function MakeButton(value As String) As Button
        Return New Button With {.Text = value, .Dock = DockStyle.Fill, .UseVisualStyleBackColor = True, .ForeColor = SystemColors.ControlText}
    End Function

    Private Shared Sub PrepareLabel(label As Label, ink As Color)
        label.Dock = DockStyle.Fill
        label.TextAlign = ContentAlignment.MiddleLeft
        label.AutoEllipsis = True
        label.UseMnemonic = False
        label.ForeColor = ink
    End Sub

    Private Shared Function Caption(value As String, ink As Color) As Label
        Dim label As New Label With {.Text = value}
        PrepareLabel(label, ink)
        Return label
    End Function

    Private Shared Function Line(button As Button, label As Label) As TableLayoutPanel
        Dim row As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1}
        row.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 155))
        row.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        row.Controls.Add(button, 0, 0)
        PrepareLabel(label, Color.WhiteSmoke)
        row.Controls.Add(label, 1, 0)
        Return row
    End Function

    Private Shared Function Card(title As String, ink As Color) As TableLayoutPanel
        Dim box As New TableLayoutPanel With {
            .Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 5, .Padding = New Padding(8),
            .BackColor = Color.FromArgb(31, 39, 52), .Margin = New Padding(3, 4, 3, 8)
        }
        box.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        For Each height As Integer In {28, 55, 37}
            box.RowStyles.Add(New RowStyle(SizeType.Absolute, height))
        Next
        box.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        box.RowStyles.Add(New RowStyle(SizeType.Absolute, 44))
        box.Controls.Add(Caption(title, ink), 0, 0)
        Return box
    End Function

    Protected Overrides Sub OnShown(e As EventArgs)
        MyBase.OnShown(e)
        If startPath IsNot Nothing Then Guarded(Sub() LoadBank(startPath, 1))
    End Sub

    Private Sub Guarded(action As Action)
        Try
            action()
        Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is InvalidDataException OrElse
                                   TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is ArgumentException OrElse
                                   TypeOf ex Is InvalidOperationException OrElse TypeOf ex Is NotSupportedException
            Report("Trasferimento non eseguito: " & ex.Message, failed:=True)
        End Try
    End Sub

    Private Sub Report(value As String, Optional failed As Boolean = False)
        result.ForeColor = If(failed, Color.FromArgb(255, 184, 132), Color.WhiteSmoke)
        result.Text = value
    End Sub

    Private Sub PickBank()
        Using picker As New OpenFileDialog With {.Title = "Scegli un archivio progressi chiuso", .Filter = "Progressi multiplayer (*.gbacarts)|*.gbacarts", .RestoreDirectory = True}
            If model IsNot Nothing Then picker.InitialDirectory = Path.GetDirectoryName(model.ArchivePath)
            If picker.ShowDialog(Me) = DialogResult.OK Then LoadBank(picker.FileName, 1)
        End Using
    End Sub

    Private Sub LoadBank(path As String, preferred As Integer)
        model = Nothing
        seat = 0
        rom = Nothing
        donor = Nothing
        destination.Clear()
        While seats.Controls.Count > 0
            seats.Controls(0).Dispose()
        End While
        ShowState()
        model = Exchange.OpenArchive(path)
        For i = 1 To model.SeatCount
            Dim number = i
            Dim item As New RadioButton With {
                .Text = $"P{number}", .AccessibleName = $"Posto P{number}", .Appearance = Appearance.Button,
                .Size = New Size(82, 32), .TextAlign = ContentAlignment.MiddleCenter,
                .UseVisualStyleBackColor = True, .ForeColor = SystemColors.ControlText
            }
            AddHandler item.CheckedChanged, Sub()
                                                If item.Checked Then SelectSeat(number)
                                            End Sub
            seats.Controls.Add(item)
        Next
        DirectCast(seats.Controls(Math.Clamp(preferred, 1, model.SeatCount) - 1), RadioButton).Checked = True
        Report("Archivio verificato. Scegli il posto e la sua ROM; nessun gioco viene avviato.")
    End Sub

    Private Sub SelectSeat(number As Integer)
        seat = number
        rom = Nothing
        donor = Nothing
        destination.Clear()
        ShowState()
        Report($"P{number} selezionato. Verifica la ROM corrispondente.")
    End Sub

    Private Sub ShowState()
        Dim selected = model IsNot Nothing AndAlso seat > 0
        Dim info = If(selected, model.Describe(seat), Nothing)
        archiveLabel.Text = If(model Is Nothing, "Nessun archivio aperto", $"{Path.GetFileName(model.ArchivePath)}   ·   {model.SeatCount} posti   ·   sorgente in sola lettura")
        tips.SetToolTip(archiveLabel, If(model Is Nothing, "", model.ArchivePath))
        seatLabel.Text = If(selected, $"P{seat}   /   {info.Media}   ·   {info.DataBytes:N0} byte   ·   RTC: {If(info.HasClock, "sì", "no")}   ·   ROM {info.RomSha256.Substring(0, 12)}…", "Nessun posto selezionato")
        tips.SetToolTip(seatLabel, If(selected, info.RomSha256, ""))
        romLabel.Text = If(rom Is Nothing, "Nessuna ROM verificata per questo posto", "ROM verificata: " & Path.GetFileName(rom))
        tips.SetToolTip(romLabel, rom)
        donorLabel.Text = If(donor Is Nothing, "Nessun salvataggio selezionato", Path.GetFileName(donor) & If(String.Equals(Path.GetExtension(donor), ".rtc", StringComparison.OrdinalIgnoreCase), "   ·   solo orologio", "   ·   RTC abbinato se presente"))
        tips.SetToolTip(donorLabel, donor)
        browseRom.Enabled = selected
        browseDonor.Enabled = rom IsNot Nothing
        importButton.Enabled = rom IsNot Nothing AndAlso donor IsNot Nothing
        chooseParent.Enabled = rom IsNot Nothing
        destination.Enabled = rom IsNot Nothing
        exportButton.Enabled = rom IsNot Nothing AndAlso (info.DataBytes > 0 OrElse info.HasClock) AndAlso Not String.IsNullOrWhiteSpace(destination.Text)
        openCopy.Enabled = lastCopy IsNot Nothing AndAlso File.Exists(lastCopy)
    End Sub

    Private Sub PickRom()
        Using picker As New OpenFileDialog With {.Title = $"Verifica la ROM per P{seat}", .Filter = "Cartucce GBA (*.gba)|*.gba", .RestoreDirectory = True}
            picker.InitialDirectory = Path.GetDirectoryName(model.ArchivePath)
            If picker.ShowDialog(Me) <> DialogResult.OK Then Return
            rom = Nothing
            donor = Nothing
            destination.Clear()
            ShowState()
            model.VerifyRom(seat, picker.FileName)
            rom = picker.FileName
        End Using
        destination.Text = Path.Combine(Path.GetDirectoryName(model.ArchivePath), $"P{seat}-{Path.GetFileNameWithoutExtension(rom)}-solo")
        ShowState()
        Report($"P{seat}: ROM verificata. Puoi importare in una copia oppure esportare il posto in una nuova cartella.")
    End Sub

    Private Sub PickDonor()
        Using picker As New OpenFileDialog With {.Title = $"Salvataggio singolo per P{seat}", .Filter = "Batteria o orologio (*.sav;*.rtc)|*.sav;*.rtc", .RestoreDirectory = True}
            picker.InitialDirectory = Path.GetDirectoryName(rom)
            If picker.ShowDialog(Me) <> DialogResult.OK Then Return
            donor = picker.FileName
        End Using
        ShowState()
        Report("Controlla il nome del salvataggio scelto. La copia sostituirà solo i dati del posto selezionato.")
    End Sub

    Private Sub ImportCopy()
        Using picker As New SaveFileDialog With {.Title = "Crea un nuovo archivio con il posto importato", .Filter = "Progressi multiplayer (*.gbacarts)|*.gbacarts", .DefaultExt = "gbacarts", .RestoreDirectory = True, .OverwritePrompt = False}
            picker.InitialDirectory = Path.GetDirectoryName(model.ArchivePath)
            picker.FileName = Path.GetFileNameWithoutExtension(model.ArchivePath) & $"-P{seat}-copia.gbacarts"
            If picker.ShowDialog(Me) <> DialogResult.OK Then Return
            model.ImportSeat(seat, rom, donor, picker.FileName)
            lastCopy = picker.FileName
        End Using
        ShowState()
        Report($"P{seat} importato in una NUOVA copia. Archivio di partenza e salvataggio singolo invariati." & vbCrLf & lastCopy)
    End Sub

    Private Sub PickParent()
        Using picker As New FolderBrowserDialog With {.Description = "Cartella superiore per l'esportazione", .UseDescriptionForTitle = True, .ShowNewFolderButton = False}
            picker.SelectedPath = Path.GetDirectoryName(model.ArchivePath)
            If picker.ShowDialog(Me) <> DialogResult.OK Then Return
            destination.Text = Path.Combine(picker.SelectedPath, $"P{seat}-{Path.GetFileNameWithoutExtension(rom)}-solo")
        End Using
    End Sub

    Private Sub ExportCopy()
        Dim folder = destination.Text.Trim()
        If Not Path.IsPathFullyQualified(folder) Then Throw New ArgumentException("Inserisci il percorso completo di una cartella nuova.")
        Dim files = model.ExportSeat(seat, rom, folder)
        Report($"P{seat} esportato in una NUOVA cartella. Archivio invariato." & vbCrLf & String.Join(vbCrLf, files))
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then tips.Dispose()
        MyBase.Dispose(disposing)
    End Sub
End Class
