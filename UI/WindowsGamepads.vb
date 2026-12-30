Imports System.Runtime.InteropServices

' Un'istantanea dello stato fisico. La struttura vuota significa scollegato;
' un controller collegato con tutti gli ingressi a zero è invece a riposo.
Public Structure GamepadSample
    Public ReadOnly Connected As Boolean
    Public ReadOnly Buttons As UShort
    Public ReadOnly LeftX, LeftY As Short

    Public Sub New(buttons As UShort, Optional leftX As Short = 0, Optional leftY As Short = 0)
        Me.Connected = True
        Me.Buttons = buttons
        Me.LeftX = leftX
        Me.LeftY = leftY
    End Sub

    ' Restituisce pulsanti premuti, non i pin attivi bassi di KEYINPUT.
    ' Stessa zona morta assiale e stessi pulsanti usati dal giocatore singolo.
    Public Function PressedKeys() As UShort
        If Not Connected Then Return 0US
        Const threshold As Integer = 16000
        Dim keys As Integer = 0
        If (Buttons And &H1000US) <> 0 Then keys = keys Or 1 ' A
        If (Buttons And &H6000US) <> 0 Then keys = keys Or 2 ' B o X
        If (Buttons And &H20US) <> 0 Then keys = keys Or 4 ' Back
        If (Buttons And &H10US) <> 0 Then keys = keys Or 8 ' Start
        If (Buttons And 8) <> 0 OrElse LeftX > threshold Then keys = keys Or 16
        If (Buttons And 4) <> 0 OrElse LeftX < -threshold Then keys = keys Or 32
        If (Buttons And 1) <> 0 OrElse LeftY > threshold Then keys = keys Or 64
        If (Buttons And 2) <> 0 OrElse LeftY < -threshold Then keys = keys Or 128
        If (Buttons And &H200US) <> 0 Then keys = keys Or 256 ' RB
        If (Buttons And &H100US) <> 0 Then keys = keys Or 512 ' LB
        Return CUShort(keys)
    End Function
End Structure

Public Interface IGamepadReader
    Function Read(slot As Integer) As GamepadSample
End Interface

' Lettura XInput di sistema, senza registrazione di driver o dispositivi virtuali.
' Una istanza per thread proprietario; nessuno stato di input condiviso tra finestre.
Public NotInheritable Class WindowsGamepads
    Implements IGamepadReader

    <StructLayout(LayoutKind.Sequential)>
    Private Structure State
        Public Packet As UInteger
        Public Buttons As UShort
        Public LeftTrigger, RightTrigger As Byte
        Public LeftX, LeftY, RightX, RightY As Short
    End Structure

    <DefaultDllImportSearchPaths(DllImportSearchPath.System32),
     DllImport("xinput1_4.dll", EntryPoint:="XInputGetState", ExactSpelling:=True)>
    Private Shared Function Read14(index As UInteger, ByRef value As State) As UInteger
    End Function

    <DefaultDllImportSearchPaths(DllImportSearchPath.System32),
     DllImport("xinput9_1_0.dll", EntryPoint:="XInputGetState", ExactSpelling:=True)>
    Private Shared Function Read910(index As UInteger, ByRef value As State) As UInteger
    End Function

    <DefaultDllImportSearchPaths(DllImportSearchPath.System32),
     DllImport("xinput1_3.dll", EntryPoint:="XInputGetState", ExactSpelling:=True)>
    Private Shared Function Read13(index As UInteger, ByRef value As State) As UInteger
    End Function

    Private Delegate Function ReadState(index As UInteger, ByRef value As State) As UInteger
    Private Shared ReadOnly Readers As ReadState() = {AddressOf Read14, AddressOf Read910, AddressOf Read13}
    Private Shared ReadOnly Versions As String() = {"XInput 1.4", "XInput 9.1.0", "XInput 1.3"}
    Private backend As Integer
    Private probed As Boolean

    Public ReadOnly Property ApiName As String
        Get
            If Not probed Then Return "XInput non interrogato"
            Return If(backend < Versions.Length, Versions(backend), "XInput non disponibile")
        End Get
    End Property

    Public Function Read(slot As Integer) As GamepadSample Implements IGamepadReader.Read
        If slot < 0 OrElse slot > 3 Then Throw New ArgumentOutOfRangeException(NameOf(slot))
        probed = True
        While backend < Readers.Length
            Dim sample As New State()
            Try
                ' Un pad assente NON significa DLL assente: non cambiare backend.
                If Readers(backend)(CUInt(slot), sample) <> 0UI Then Return Nothing
                Return New GamepadSample(sample.Buttons, sample.LeftX, sample.LeftY)
            Catch ex As Exception When TypeOf ex Is DllNotFoundException OrElse TypeOf ex Is EntryPointNotFoundException OrElse TypeOf ex Is BadImageFormatException
                backend += 1
            End Try
        End While
        Return Nothing
    End Function
End Class
