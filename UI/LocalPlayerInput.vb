' Stato host del multiplayer. Un solo thread (quello della finestra o del test).
' Si salvano nel checkpoint i pin dei due GBA, non dispositivi, timer host o assegnazioni.
Public NotInheritable Class LocalPlayerInput
    Public Enum Seat
        Parent
        Child
        Third
        Fourth
    End Enum

    Public Enum PadStatus
        KeyboardOnly
        Suspended
        Searching
        Disconnected
        WaitForNeutral
        Ready
    End Enum

    Public Const NoPad As Integer = -1
    Private Const AllKeys As UShort = &H3FFUS
    Private Const RetryMs As Integer = 1000

    Private NotInheritable Class Port
        Public Slot As Integer
        Public Keyboard, Gamepad As UShort
        Public Probed, Connected As Boolean
        Public WaitNeutral As Boolean = True
        Public RetryAt As Long

        Public Sub New(index As Integer)
            Slot = index
        End Sub

        Public Sub ForgetPad()
            Gamepad = 0US
            Probed = False
            Connected = False
            WaitNeutral = True
            RetryAt = 0
        End Sub
    End Class

    Private ReadOnly reader As IGamepadReader
    Private ReadOnly ports As Port()
    Private accepting As Boolean

    Public Sub New(reader As IGamepadReader)
        Me.New(reader, 2)
    End Sub

    Public Sub New(reader As IGamepadReader, count As Integer)
        ArgumentNullException.ThrowIfNull(reader)
        If count < 2 OrElse count > 4 Then Throw New ArgumentOutOfRangeException(NameOf(count))
        Me.reader = reader
        ports = Enumerable.Range(0, count).Select(Function(i) New Port(i)).ToArray()
    End Sub

    Private Function IndexOf(player As Seat) As Integer
        If CInt(player) < 0 OrElse CInt(player) >= ports.Length Then Throw New ArgumentOutOfRangeException(NameOf(player))
        Return CInt(player)
    End Function

    Public Function SlotFor(player As Seat) As Integer
        Return ports(IndexOf(player)).Slot
    End Function

    Public Function StatusFor(player As Seat) As PadStatus
        Dim p = ports(IndexOf(player))
        If p.Slot = NoPad Then Return PadStatus.KeyboardOnly
        If Not accepting Then Return PadStatus.Suspended
        If Not p.Probed Then Return PadStatus.Searching
        If Not p.Connected Then Return PadStatus.Disconnected
        Return If(p.WaitNeutral, PadStatus.WaitForNeutral, PadStatus.Ready)
    End Function

    ' Il menu può elencare anche gli slot non assegnati: questa scansione esplicita
    ' non arma i pad, non consegna tasti e non tocca i timer del polling normale.
    Public Function InspectSlots() As Boolean()
        Dim connected(3) As Boolean
        For slot = 0 To connected.Length - 1
            connected(slot) = reader.Read(slot).Connected
        Next
        Return connected
    End Function

    Public Sub Assign(player As Seat, slot As Integer)
        If slot < NoPad OrElse slot > 3 Then Throw New ArgumentOutOfRangeException(NameOf(slot))
        Dim target = ports(IndexOf(player))
        If target.Slot = slot Then Return
        ' Scambiare soltanto i due posti coinvolti; non rilasciare i pad degli altri.
        If slot <> NoPad Then
            For Each other In ports
                If other.Slot <> slot Then Continue For
                other.Slot = target.Slot
                other.ForgetPad()
                Exit For
            Next
        End If
        target.Slot = slot
        target.ForgetPad()
    End Sub

    Public Sub SwapPads()
        Dim first = ports(0).Slot, second = ports(1).Slot
        If first = second Then Return
        ports(0).Slot = second
        ports(1).Slot = first
        ports(0).ForgetPad()
        ports(1).ForgetPad()
    End Sub

    Public Sub RotatePads()
        Dim initial = ports(0).Slot
        For i = 0 To ports.Length - 1
            Dim slot = If(i + 1 < ports.Length, ports(i + 1).Slot, initial)
            If ports(i).Slot = slot Then Continue For
            ports(i).Slot = slot
            ports(i).ForgetPad()
        Next
    End Sub

    Public Sub EnableInput(enabled As Boolean)
        If accepting = enabled Then Return
        accepting = enabled
        For Each p In ports
            p.Keyboard = 0US
            p.ForgetPad()
        Next
    End Sub

    Public Sub KeyChange(player As Seat, mask As UShort, down As Boolean)
        Dim p = ports(IndexOf(player))
        If Not accepting Then Return
        mask = mask And AllKeys
        p.Keyboard = If(down, p.Keyboard Or mask, p.Keyboard And Not mask)
    End Sub

    Public Sub Poll(nowMs As Long)
        If Not accepting Then Return
        For Each p In ports
            If p.Slot = NoPad OrElse (Not p.Connected AndAlso nowMs < p.RetryAt) Then Continue For
            Dim sample = reader.Read(p.Slot)
            p.Probed = True
            p.Connected = sample.Connected
            If Not p.Connected Then
                p.Gamepad = 0US
                p.WaitNeutral = True
                p.RetryAt = nowMs + RetryMs
            Else
                Dim pressed = sample.PressedKeys()
                If pressed = 0 Then p.WaitNeutral = False
                p.Gamepad = If(p.WaitNeutral, 0US, pressed)
            End If
        Next
    End Sub

    Public Function Pins(player As Seat) As UShort
        Dim p = ports(IndexOf(player))
        Return CUShort(AllKeys Xor (p.Keyboard Or p.Gamepad))
    End Function
End Class
