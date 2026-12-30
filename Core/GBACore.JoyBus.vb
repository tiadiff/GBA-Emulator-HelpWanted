Partial Public Class GBACore
    Private joyHost As JoyBusHost

    ' Mailbox bit assignments and the status returned by READ follow mGBA's
    ' GBA-side JOY interface. No transmission is manufactured from a CPU write.
    Private Const JoyRxPending As Byte = &H2
    Private Const JoyTxPending As Byte = &H8
    Private Const JoyFlags As Byte = &H3A

    Private Function InJoyMode() As Boolean
        Return (ReadIO16(&H134) And &HC000US) = &HC000US
    End Function

    Private Shared Function IsJoyRegister(offset As Integer) As Boolean
        Return (offset >= &H140 AndAlso offset <= &H143) OrElse (offset >= &H150 AndAlso offset <= &H15B)
    End Function

    Private Sub WriteJoyByte(offset As Integer, value As Byte)
        Select Case offset
            Case &H140
                ' W1C completion bits are independent from the IRQ enable (bit 6).
                IO(&H140) = (IO(&H140) And CByte(7) And Not value) Or (value And CByte(&H40))
            Case &H150 To &H153
                IO(offset) = value
            Case &H154 To &H157
                IO(offset) = value
                IO(&H158) = IO(&H158) Or JoyTxPending
            Case &H158
                ' Only the two general-purpose bits are guest-writable.
                IO(&H158) = (IO(&H158) And (JoyTxPending Or JoyRxPending)) Or (value And CByte(&H30))
            Case Else
                ' Upper lanes of JOYCNT and JOYSTAT are not connected.
        End Select
    End Sub

    Private Sub JoyComplete(flag As Byte)
        IO(&H140) = IO(&H140) Or flag
        If (IO(&H140) And &H40) <> 0 Then RequestInterrupt(&H80, masterClock)
    End Sub

    ' A local, packet-level external master; the GBA remains a peripheral.
    ' Call between guest steps on the core's owner thread. Commands are atomic:
    ' IO and IF already belong to single-core slots, with no pending host FIFO.
    Public NotInheritable Class JoyBusHost
        Implements IDisposable
        Private machine As GBACore

        Private Sub New(core As GBACore)
            machine = core
            core.joyHost = Me
        End Sub

        Public Shared Function Connect(core As GBACore) As JoyBusHost
            ArgumentNullException.ThrowIfNull(core)
            If core.joyHost IsNot Nothing OrElse core.multiWire IsNot Nothing OrElse core.gpioWire IsNot Nothing Then
                Throw New InvalidOperationException("La porta link è già in uso.")
            End If
            Return New JoyBusHost(core)
        End Function

        Public ReadOnly Property Ready As Boolean
            Get
                Return machine IsNot Nothing AndAlso machine.InJoyMode() AndAlso Not machine.IsStopped
            End Get
        End Property

        ' Bytes in transmission order. Unknown command or unselected/stopped
        ' device: no reply. A malformed known packet is rejected without effects.
        Public Function Exchange(request As Byte()) As Byte()
            If machine Is Nothing Then Throw New ObjectDisposedException(NameOf(JoyBusHost))
            ArgumentNullException.ThrowIfNull(request)
            If request.Length = 0 Then Throw New ArgumentException("Comando JoyBus vuoto.", NameOf(request))
            Dim op = request(0)
            Select Case op
                Case &H0, &H14, &H15, &HFF
                    If request.Length <> If(op = &H15, 5, 1) Then Throw New ArgumentException("Lunghezza del comando JoyBus non valida.", NameOf(request))
                Case Else
                    Return Array.Empty(Of Byte)()
            End Select
            If Not Ready Then Return Array.Empty(Of Byte)()

            Dim c = machine, status = CByte(c.IO(&H158) And JoyFlags)
            Select Case op
                Case &H0, &HFF
                    ' Bus reset notifies the guest. It is not a CPU/cartridge reset.
                    If op = &HFF Then c.JoyComplete(1)
                    Return New Byte() {0, 4, status}
                Case &H15
                    Array.Copy(request, 1, c.IO, &H150, 4)
                    c.IO(&H158) = status Or JoyRxPending
                    c.JoyComplete(2)
                    Return New Byte() {c.IO(&H158)}
                Case Else ' 14h: capture the guest's latched word and pre-consumption status.
                    Dim reply As Byte() = {c.IO(&H154), c.IO(&H155), c.IO(&H156), c.IO(&H157), status}
                    c.IO(&H158) = status And Not JoyTxPending
                    c.JoyComplete(4)
                    Return reply
            End Select
        End Function

        Public Sub Dispose() Implements IDisposable.Dispose
            If machine Is Nothing Then Return
            machine.joyHost = Nothing
            machine = Nothing
        End Sub
    End Class
End Class
