Imports System.IO

Partial Public Class GBACore
    Private Shared ReadOnly RtcMarker As Byte() = Text.Encoding.ASCII.GetBytes("SIIRTC_V")
    Private rtc As New CartridgeRtc()
    Public Property ClockSource As TimeProvider = TimeProvider.System

    Public ReadOnly Property HasRtc As Boolean
        Get
            Return rtc.Present
        End Get
    End Property

    Private Sub WriteGpio(offset As Integer, value As UShort)
        If rtc.Present AndAlso offset >= &HC4 AndAlso offset <= &HC8 Then
            rtc.Write(offset, value, ClockSource)
            If rtc.Dirty Then BatteryModified = True
        End If
    End Sub

    ' Orologio S-3511A: GPIO è sul bus ROM a 16 bit. CS delimita le transazioni;
    ' SCK campiona SIO al fronte di salita e rende disponibile l'uscita in discesa.
    Private NotInheritable Class CartridgeRtc
        Public Present As Boolean
        Public Dirty As Boolean
        Public Readable As Boolean
        Private data, direction As Integer
        Private command As Integer = -1
        Private count, shift, nextBit, output As Integer
        Private ReadOnly payload(6) As Byte
        Private driven As Boolean
        Private status As Byte = &H40
        Private weekOffset As Integer
        Private adjusted As Boolean
        Private deltaTicks As Long
        Private Shared ReadOnly origin As New DateTime(2000, 1, 1)
        Private Shared ReadOnly century As Long = New DateTime(2100, 1, 1).Ticks - origin.Ticks

        Private Function Calendar(clock As TimeProvider) As DateTime
            Dim ticks = If(adjusted, clock.GetUtcNow().UtcTicks + deltaTicks, clock.GetLocalNow().Ticks)
            Return origin.AddTicks(((ticks - origin.Ticks) Mod century + century) Mod century)
        End Function

        Private Sub SetCalendar(value As DateTime, clock As TimeProvider)
            deltaTicks = (value.Ticks - clock.GetUtcNow().UtcTicks) Mod century
            adjusted = True
        End Sub

        Private Shared Function Bcd(value As Integer) As Byte
            Return CByte((value \ 10) * 16 + value Mod 10)
        End Function

        Private Shared Function FromBcd(value As Integer) As Integer
            If (value And 15) > 9 OrElse (value >> 4) > 9 Then Return -1
            Return (value >> 4) * 10 + (value And 15)
        End Function

        Private Function Length() As Integer
            Select Case command >> 1
                Case 1 : Return 1
                Case 2 : Return 7
                Case 3 : Return 3
                Case Else : Return 0
            End Select
        End Function

        Private Sub Latch(clock As TimeProvider)
            If command >> 1 = 1 Then
                payload(0) = status
                Return
            End If
            Dim t = Calendar(clock)
            Dim i As Integer = 0
            If command >> 1 = 2 Then
                payload(0) = Bcd(t.Year Mod 100)
                payload(1) = Bcd(t.Month)
                payload(2) = Bcd(t.Day)
                payload(3) = CByte((CInt(t.DayOfWeek) + weekOffset) Mod 7)
                i = 4
            End If
            payload(i) = Bcd(If((status And &H40) <> 0, t.Hour, t.Hour Mod 12)) Or If(t.Hour >= 12, &H80, 0)
            payload(i + 1) = Bcd(t.Minute)
            payload(i + 2) = Bcd(t.Second)
        End Sub

        Private Sub CommitCalendar(clock As TimeProvider)
            Dim full = command >> 1 = 2
            Dim i = If(full, 4, 0)
            Dim today = Calendar(clock)
            Dim year = If(full, 2000 + FromBcd(payload(0)), today.Year)
            Dim month = If(full, FromBcd(payload(1)), today.Month)
            Dim day = If(full, FromBcd(payload(2)), today.Day)
            Dim hour = FromBcd(payload(i) And &H3F)
            Dim minute = FromBcd(payload(i + 1) And &H7F)
            Dim second = FromBcd(payload(i + 2) And &H7F)
            If hour < 0 OrElse minute < 0 OrElse minute > 59 OrElse second < 0 OrElse second > 59 Then Return
            If (status And &H40) = 0 Then
                If hour >= 12 Then Return
                If (payload(i) And &H80) <> 0 Then hour += 12
            End If
            If year < 2000 OrElse month < 1 OrElse month > 12 OrElse day < 1 OrElse
                day > DateTime.DaysInMonth(year, month) OrElse hour >= 24 OrElse (full AndAlso payload(3) > 6) Then Return
            Dim t As New DateTime(year, month, day, hour, minute, second)
            If full Then weekOffset = (CInt(payload(3)) - CInt(t.DayOfWeek) + 7) Mod 7
            SetCalendar(t, clock)
            Dirty = True
        End Sub

        Private Function HostSio() As Integer
            Return If((direction And 2) = 0, 1, (data >> 1) And 1)
        End Function

        Public Function Read(offset As Integer) As UShort
            Select Case offset
                Case &HC4
                    Dim pins = data And direction
                    If (direction And 2) = 0 AndAlso (Not driven OrElse output <> 0) Then pins = pins Or 2
                    Return CUShort(pins)
                Case &HC6 : Return CUShort(direction)
                Case Else : Return 1US
            End Select
        End Function

        Public Sub Write(offset As Integer, value As UShort, clock As TimeProvider)
            If offset = &HC8 Then
                Readable = (value And 1US) <> 0
                Return
            End If
            Dim oldPins = data And direction, oldSio = HostSio()
            If offset = &HC4 Then data = value And 15 Else direction = value And 15
            Dim pins = data And direction
            If (pins And 4) = 0 Then
                If (oldPins And 4) <> 0 Then
                    If command = 2 AndAlso count = 8 Then SetStatus(shift)
                    ResetSerial()
                End If
                Return
            End If
            ' Con CS basso SCK è visto alto, indipendentemente dal valore esterno.
            Dim wasHigh = (oldPins And 4) = 0 OrElse (oldPins And 1) <> 0
            Dim high = (pins And 1) <> 0
            If wasHigh AndAlso Not high Then
                If command >= 0 AndAlso (command And 1) <> 0 Then DriveBit(oldSio And HostSio())
            ElseIf Not wasHigh AndAlso high Then
                SampleBit(oldSio, clock)
            End If
        End Sub

        Public Sub ResetPorts()
            data = 0
            direction = 0
            Readable = False
            Dirty = False
            ResetSerial()
        End Sub

        Private Sub ResetSerial()
            command = -1
            count = 0
            shift = 0
            nextBit = 0
            driven = False
            output = 1
        End Sub

        Private Sub SetStatus(bits As Integer)
            Dim value = CByte(bits And &H6A)
            If status <> value Then Dirty = True
            status = value
        End Sub

        Private Sub SampleBit(bit As Integer, clock As TimeProvider)
            If command < 0 Then
                shift = ((shift << 1) Or bit) And &HFF
                count += 1
                If count <> 8 Then Return
                If (shift And &HF0) = &H60 Then command = shift And 15
                count = 0
                shift = 0
                If command = 0 Then
                    SetStatus(0)
                    SetCalendar(origin, clock)
                    weekOffset = (7 - CInt(origin.DayOfWeek)) Mod 7
                    Dirty = True
                ElseIf command >= 0 AndAlso (command And 1) <> 0 AndAlso Length() <> 0 Then
                    Latch(clock)
                End If
                Return
            End If
            If (command And 1) <> 0 OrElse Length() = 0 Then Return
            shift = (shift >> 1) Or (bit << 7)
            If command = 2 Then
                ' Un nono fronte ricampiona la finestra scorrevole di otto bit.
                If count = 8 Then
                    SetStatus(shift)
                    count = 0
                End If
                count += 1
            ElseIf count < Length() * 8 Then
                count += 1
                If (count And 7) = 0 Then payload((count >> 3) - 1) = CByte(shift)
                If count = Length() * 8 Then CommitCalendar(clock)
            End If
        End Sub

        Private Sub DriveBit(host As Integer)
            Dim size = Length() * 8
            If size = 0 Then Return
            If driven AndAlso host = 0 Then
                ' Uscita open-drain: la contesa azzera il bit precedente del
                ' registro di scorrimento, non il registro calendario sottostante.
                Dim previous = (nextBit + size - 1) Mod size
                payload(previous >> 3) = payload(previous >> 3) And Not (1 << (previous And 7))
            End If
            output = (payload(nextBit >> 3) >> (nextBit And 7)) And 1
            nextBit = (nextBit + 1) Mod size
            driven = True
        End Sub

        Public Sub Transfer(state As StateStream, clock As TimeProvider)
            Dim enabled = Present
            state.Field(enabled)
            ' Nell'anteprima il core temporaneo non ha una ROM da cui rilevare l'RTC.
            If state.Inspecting Then Present = enabled
            If Present <> enabled Then Throw New InvalidDataException("Periferica RTC non compatibile.")
            If Not Present Then Return
            state.Field(direction)
            state.Field(data)
            state.Field(Readable)
            state.Field(command)
            state.Field(count)
            state.Field(shift)
            state.Field(nextBit)
            state.Field(output)
            state.Field(driven)
            state.Block(payload)
            state.Field(status)
            state.Field(weekOffset)
            Dim ticks As Long = If(state.Reading, 0L, Calendar(clock).Ticks)
            state.Field(ticks)
            If direction < 0 OrElse direction > 15 OrElse data < 0 OrElse data > 15 OrElse
                command < -1 OrElse command > 15 OrElse count < 0 OrElse count > 56 OrElse
                (command < 0 AndAlso count >= 8) OrElse (command = 2 AndAlso count > 8) OrElse
                shift < 0 OrElse shift > 255 OrElse nextBit < 0 OrElse nextBit >= Math.Max(1, Length() * 8) OrElse
                output < 0 OrElse output > 1 OrElse (CInt(status) And Not &H6A) <> 0 OrElse
                weekOffset < 0 OrElse weekOffset >= 7 OrElse ticks < origin.Ticks OrElse ticks >= origin.Ticks + century Then
                Throw New InvalidDataException("Stato dell'orologio non valido.")
            End If
            If state.Reading Then
                SetCalendar(New DateTime(ticks), clock)
                Dirty = False
            End If
        End Sub

        ' Sidecar separato: i dati EEPROM/SRAM/Flash rimangono nel formato grezzo.
        Public Sub Battery(stream As StateStream, identity As Byte())
            stream.Tag(&H31435452UI) ' RTC1
            Dim id As Byte() = DirectCast(identity.Clone(), Byte())
            stream.Block(id)
            Dim flags = status, weekday = weekOffset, setTime = adjusted, offset = deltaTicks
            stream.Field(flags)
            stream.Field(weekday)
            stream.Field(setTime)
            stream.Field(offset)
            If Not id.SequenceEqual(identity) OrElse (CInt(flags) And Not &H6A) <> 0 OrElse
                weekday < 0 OrElse weekday >= 7 OrElse offset <= -century OrElse offset >= century OrElse
                (stream.Reading AndAlso Not stream.AtEnd) Then Throw New InvalidDataException("File RTC non valido.")
            If stream.Reading Then
                status = flags
                weekOffset = weekday
                adjusted = setTime
                deltaTicks = offset
                Dirty = False
            End If
        End Sub
    End Class
End Class
