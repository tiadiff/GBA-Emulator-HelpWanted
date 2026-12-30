Imports System.IO
Imports Exchange = WinFormsApp1.GBACore.CartridgeExchange
Imports Choice = WinFormsApp1.GBACore.CartridgeExchange.TeamSeat

' Builds an offline roster of immutable source seats. No guest starts until
' the user has publishedTeam a new archive AND explicitly chooses to play it.
Friend NotInheritable Class CartridgeTeamForm
    Inherits Form

    Private ReadOnly startPath As String
    Private current As Exchange
    Private publishedTeam As Exchange
    Private ReadOnly roster As New List(Of Choice)()
    Private ReadOnly sourceTitle As New Label()
    Private ReadOnly addButtons(3) As Button
    Private ReadOnly descriptions(3) As Label
    Private ReadOnly list As New ListBox With {.Dock = DockStyle.Fill, .HorizontalScrollbar = True, .AccessibleName = "Ordine della squadra"}
    Private ReadOnly details As New Label()
    Private ReadOnly moveUp As Button = ActionButton("Sposta su")
    Private ReadOnly moveDown As Button = ActionButton("Sposta giù")
    Private ReadOnly remove As Button = ActionButton("Rimuovi")
    Private ReadOnly save As Button = ActionButton("Crea nuovo archivio…")
    Private ReadOnly play As Button = ActionButton("Avvia squadra…")
    Private ReadOnly message As New Label()
    Private ReadOnly tips As New ToolTip()
    Private Shared ReadOnly Blue As Color = Color.FromArgb(128, 216, 239)
    Private Shared ReadOnly Gold As Color = Color.FromArgb(251, 201, 125)
    Private Shared ReadOnly PanelInk As Color = Color.FromArgb(31, 39, 52)

    Public Sub New(Optional archive As String = Nothing)
        startPath = archive
        Text = "VB-GBA | Componi squadra"
        StartPosition = FormStartPosition.CenterScreen
        ClientSize = New Size(950, 520)
        MinimumSize = New Size(800, 525)
        AutoScaleMode = AutoScaleMode.Dpi
        BackColor = Color.FromArgb(21, 27, 36)
        ForeColor = Color.WhiteSmoke

        Dim page As New TableLayoutPanel With {.Dock = DockStyle.Fill, .RowCount = 5, .ColumnCount = 1, .Padding = New Padding(12)}
        page.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        For Each h As Integer In {32, 42}
            page.RowStyles.Add(New RowStyle(SizeType.Absolute, h))
        Next
        page.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        page.RowStyles.Add(New RowStyle(SizeType.Absolute, 46))
        page.RowStyles.Add(New RowStyle(SizeType.Absolute, 46))
        Controls.Add(page)
        page.Controls.Add(Caption("VB-GBA   /   COMPONI SQUADRA", Color.White), 0, 0)
        page.Controls.Add(Caption("Aggiungi da due a quattro giocatori da archivi chiusi. Ordina i posti a destra, poi crea una copia.", ForeColor), 0, 1)

        Dim columns As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 1}
        columns.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 48))
        columns.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 52))
        page.Controls.Add(columns, 0, 2)
        Dim left As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 2, .RowCount = 8, .Padding = New Padding(7), .BackColor = PanelInk}
        left.ColumnStyles.Add(New ColumnStyle(SizeType.Absolute, 128))
        left.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        For Each h As Integer In {28, 39, 34, 37, 37, 37, 37}
            left.RowStyles.Add(New RowStyle(SizeType.Absolute, h))
        Next
        left.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        columns.Controls.Add(left, 0, 0)
        AddWide(left, Caption("1   /   ARCHIVIO SORGENTE", Blue), 0)
        Dim open = ActionButton("Apri archivio…")
        AddHandler open.Click, Sub() Guarded(AddressOf PickSource)
        AddWide(left, open, 1)
        FormatLabel(sourceTitle, Blue)
        AddWide(left, sourceTitle, 2)
        For i = 0 To 3
            Dim number = i + 1
            addButtons(i) = ActionButton($"Aggiungi P{number}")
            descriptions(i) = Caption("", ForeColor)
            AddHandler addButtons(i).Click, Sub() Guarded(Sub() AddSeat(number))
            left.Controls.Add(addButtons(i), 0, 3 + i)
            left.Controls.Add(descriptions(i), 1, 3 + i)
        Next
        AddWide(left, Caption("Puoi aprire un altro archivio senza perdere i posti già scelti.", ForeColor), 7)

        Dim right As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = 1, .RowCount = 4, .Padding = New Padding(7), .BackColor = PanelInk}
        right.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100))
        right.RowStyles.Add(New RowStyle(SizeType.Absolute, 28))
        right.RowStyles.Add(New RowStyle(SizeType.Percent, 100))
        right.RowStyles.Add(New RowStyle(SizeType.Absolute, 54))
        right.RowStyles.Add(New RowStyle(SizeType.Absolute, 40))
        columns.Controls.Add(right, 1, 0)
        right.Controls.Add(Caption("2   /   NUOVI POSTI   ·   P1 È IL GENITORE", Gold), 0, 0)
        list.BackColor = BackColor
        list.ForeColor = ForeColor
        list.IntegralHeight = False
        right.Controls.Add(list, 0, 1)
        FormatLabel(details, Gold)
        right.Controls.Add(details, 0, 2)
        right.Controls.Add(ButtonRow(moveUp, moveDown, remove), 0, 3)
        AddHandler list.SelectedIndexChanged, Sub() UpdateControls()
        AddHandler moveUp.Click, Sub() MoveSelected(-1)
        AddHandler moveDown.Click, Sub() MoveSelected(1)
        AddHandler remove.Click, Sub() RemoveSelected()
        AddHandler save.Click, Sub() Guarded(AddressOf Publish)
        AddHandler play.Click, Sub() Guarded(AddressOf PlayCreated)
        page.Controls.Add(ButtonRow(save, play), 0, 3)
        FormatLabel(message, ForeColor)
        message.AccessibleName = "Esito composizione"
        page.Controls.Add(message, 0, 4)
        UpdateControls()
        Report("Apri un archivio progressi. Nessuna modifica verrà scritta sugli originali.")
    End Sub

    Private Shared Function ActionButton(title As String) As Button
        Return New Button With {.Text = title, .Dock = DockStyle.Fill, .ForeColor = SystemColors.ControlText, .UseVisualStyleBackColor = True}
    End Function

    Private Shared Sub FormatLabel(label As Label, ink As Color)
        label.Dock = DockStyle.Fill
        label.ForeColor = ink
        label.TextAlign = ContentAlignment.MiddleLeft
        label.UseMnemonic = False
        label.AutoEllipsis = True
    End Sub

    Private Shared Function Caption(title As String, ink As Color) As Label
        Dim label As New Label With {.Text = title}
        FormatLabel(label, ink)
        Return label
    End Function

    Private Shared Sub AddWide(box As TableLayoutPanel, item As Control, row As Integer)
        box.Controls.Add(item, 0, row)
        box.SetColumnSpan(item, 2)
    End Sub

    Private Shared Function ButtonRow(ParamArray buttons As Button()) As TableLayoutPanel
        Dim row As New TableLayoutPanel With {.Dock = DockStyle.Fill, .ColumnCount = buttons.Length, .RowCount = 1, .Margin = Padding.Empty}
        For i = 0 To buttons.Length - 1
            row.ColumnStyles.Add(New ColumnStyle(SizeType.Percent, 100.0F / buttons.Length))
            row.Controls.Add(buttons(i), i, 0)
        Next
        Return row
    End Function

    Private Sub Report(value As String, Optional failed As Boolean = False)
        message.ForeColor = If(failed, Gold, Color.WhiteSmoke)
        message.Text = value
        tips.SetToolTip(message, value)
    End Sub

    Private Sub Guarded(action As Action)
        Try
            action()
        Catch ex As Exception When TypeOf ex Is IOException OrElse TypeOf ex Is InvalidDataException OrElse
                                   TypeOf ex Is UnauthorizedAccessException OrElse TypeOf ex Is ArgumentException OrElse
                                   TypeOf ex Is InvalidOperationException OrElse TypeOf ex Is NotSupportedException
            Report("Operazione non eseguita: " & ex.Message, failed:=True)
        End Try
    End Sub

    Protected Overrides Sub OnShown(e As EventArgs)
        MyBase.OnShown(e)
        If startPath IsNot Nothing Then Guarded(Sub() LoadSource(startPath))
    End Sub

    Private Sub PickSource()
        Using picker As New OpenFileDialog With {.Title = "Apri un archivio sorgente chiuso", .Filter = "Progressi cartucce (*.gbacarts)|*.gbacarts", .RestoreDirectory = True}
            If current IsNot Nothing Then picker.InitialDirectory = Path.GetDirectoryName(current.ArchivePath)
            If picker.ShowDialog(Me) = DialogResult.OK Then LoadSource(picker.FileName)
        End Using
    End Sub

    Private Sub LoadSource(path As String)
        current = Exchange.OpenArchive(path)
        UpdateControls()
        Report("Sorgente verificata. Scegli il posto originale da aggiungere alla squadra.")
    End Sub

    Private Sub AddSeat(number As Integer)
        Dim choice = current.SelectForTeam(number)
        If roster.Count >= 4 OrElse AlreadySelected(number) Then Return
        roster.Add(choice)
        RosterChanged(roster.Count - 1)
    End Sub

    Private Function AlreadySelected(number As Integer) As Boolean
        Return current IsNot Nothing AndAlso roster.Any(Function(item) item.Info.Number = number AndAlso
            String.Equals(item.Source.ArchivePath, current.ArchivePath, StringComparison.OrdinalIgnoreCase))
    End Function

    Private Sub MoveSelected(delta As Integer)
        Dim i = list.SelectedIndex, dest = i + delta
        If i < 0 OrElse dest < 0 OrElse dest >= roster.Count Then Return
        Dim choice = roster(i)
        roster.RemoveAt(i)
        roster.Insert(dest, choice)
        RosterChanged(dest)
    End Sub

    Private Sub RemoveSelected()
        Dim i = list.SelectedIndex
        If i < 0 OrElse i >= roster.Count Then Return
        roster.RemoveAt(i)
        RosterChanged(Math.Min(i, roster.Count - 1))
    End Sub

    Private Sub RosterChanged(index As Integer)
        publishedTeam = Nothing
        list.BeginUpdate()
        Try
            list.Items.Clear()
            For i = 0 To roster.Count - 1
                Dim choice = roster(i), label = Path.GetFileName(choice.Source.ArchivePath)
                list.Items.Add($"P{i + 1}   ←   {label}    /    P{choice.Info.Number}    ·    {choice.Info.Media}")
            Next
            list.SelectedIndex = index
        Finally
            list.EndUpdate()
        End Try
        UpdateControls()
        Report($"Squadra in preparazione: {roster.Count} posti. Non è stato scritto alcun archivio.")
    End Sub

    Private Sub UpdateControls()
        sourceTitle.Text = If(current Is Nothing, "Nessuna sorgente", Path.GetFileName(current.ArchivePath) & $"    ·    {current.SeatCount} posti")
        tips.SetToolTip(sourceTitle, If(current Is Nothing, "", current.ArchivePath))
        For i = 0 To 3
            Dim present = current IsNot Nothing AndAlso i < current.SeatCount
            addButtons(i).Enabled = present AndAlso roster.Count < 4 AndAlso Not AlreadySelected(i + 1)
            If present Then
                Dim info = current.Describe(i + 1)
                descriptions(i).Text = $"{info.Media} · {info.DataBytes:N0} byte{If(info.HasClock, " + RTC", "")}"
                tips.SetToolTip(descriptions(i), info.RomSha256)
            Else
                descriptions(i).Text = "—"
                tips.SetToolTip(descriptions(i), "")
            End If
        Next
        Dim ix = list.SelectedIndex, selected = ix >= 0 AndAlso ix < roster.Count
        moveUp.Enabled = selected AndAlso ix > 0
        moveDown.Enabled = selected AndAlso ix + 1 < roster.Count
        remove.Enabled = selected
        save.Enabled = roster.Count >= 2
        play.Enabled = publishedTeam IsNot Nothing
        If selected Then
            Dim choice = roster(ix)
            details.Text = $"Origine: P{choice.Info.Number}    ·    ROM: {choice.Info.RomSha256.Substring(0, 12)}…" & vbCrLf & choice.Source.ArchivePath
            tips.SetToolTip(details, choice.Source.ArchivePath & vbCrLf & choice.Info.RomSha256)
        Else
            details.Text = "Seleziona un giocatore per vedere la sorgente o cambiarne la posizione."
            tips.SetToolTip(details, "")
        End If
    End Sub

    Private Sub Publish()
        Using picker As New SaveFileDialog With {
            .Title = "Crea un nuovo archivio di squadra", .Filter = "Progressi cartucce (*.gbacarts)|*.gbacarts",
            .DefaultExt = "gbacarts", .AddExtension = True, .RestoreDirectory = True, .OverwritePrompt = False,
            .FileName = $"Squadra-{roster.Count}P.gbacarts", .InitialDirectory = Path.GetDirectoryName(roster(0).Source.ArchivePath)
        }
            If picker.ShowDialog(Me) <> DialogResult.OK Then Return
            publishedTeam = Exchange.ComposeTeam(picker.FileName, roster.ToArray())
        End Using
        UpdateControls()
        Report($"Squadra da {publishedTeam.SeatCount} creata: {Path.GetFileName(publishedTeam.ArchivePath)}. Gli archivi sorgente sono invariati.")
    End Sub

    Private Sub PlayCreated()
        If publishedTeam Is Nothing Then Return
        Dim known As New Dictionary(Of String, String)(StringComparer.Ordinal)
        Dim roms(publishedTeam.SeatCount - 1) As String
        Using picker As New OpenFileDialog With {.RestoreDirectory = True, .Filter = "Cartucce GBA (*.gba)|*.gba", .InitialDirectory = Path.GetDirectoryName(publishedTeam.ArchivePath)}
            For i = 0 To roms.Length - 1
                Dim info = publishedTeam.Describe(i + 1), found As String = Nothing
                If Not known.TryGetValue(info.RomSha256, found) Then
                    picker.Title = $"Verifica la ROM di squadra per P{i + 1}"
                    picker.FileName = ""
                    If picker.ShowDialog(Me) <> DialogResult.OK Then Return
                    found = picker.FileName
                    publishedTeam.VerifyRom(i + 1, found)
                    known.Add(info.RomSha256, found)
                End If
                roms(i) = found
            Next
        End Using
        ' Check the preview under the game lease, even if a ROM picker was open a long time.
        Using game As New LocalLinkForm(roms, Nothing, GBACore.LocalCableKind.Multiplayer, verifiedArchive:=publishedTeam)
            game.Icon = Me.Icon
            game.ShowDialog(Me)
            publishedTeam = game.LastCommittedTeam
        End Using
        UpdateControls()
        Report("Sessione chiusa. I progressi della squadra usano solo il nuovo archivio.")
    End Sub

    Protected Overrides Sub Dispose(disposing As Boolean)
        If disposing Then tips.Dispose()
        MyBase.Dispose(disposing)
    End Sub
End Class
