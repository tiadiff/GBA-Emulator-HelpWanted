' Stato host del multiplayer. Un solo thread (quello della finestra o del test).
' Si salvano nel checkpoint i pin dei due GBA, non dispositivi, timer host o assegnazioni.
Public NotInheritable Class LocalPlayerInput
    Public Enum Seat
        Parent
        Child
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
    Private ReadOnly ports As Port() = {New Port(0), New Port(1)}
    Private accepting As Boolean

    Public Sub New(reader As IGamepadReader)
        ArgumentNullException.ThrowIfNull(reader)
        Me.reader = reader
    End Sub

    Private Function IndexOf(player As Seat) As Integer
        If player <> Seat.Parent AndAlso player <> Seat.Child Then Throw New ArgumentOutOfRangeException(NameOf(player))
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
        Dim i = IndexOf(player), target = ports(i), other = ports(1 - i)
        If target.Slot = slot Then Return
        ' Uno slot già assegnato passa di mano: l'altro giocatore riceve quello vecchio.
        If slot <> NoPad AndAlso other.Slot = slot Then
            other.Slot = target.Slot
            other.ForgetPad()
        End If
        target.Slot = slot
        target.ForgetPad()
    End Sub

    Public Sub SwapPads()
        Dim first = ports(0).Slot, second = ports(1).Slot
        If first = second Then Return
        ports(0).Slot = second
        ports(1).Slot = first
        For Each p In ports
            p.ForgetPad()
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
