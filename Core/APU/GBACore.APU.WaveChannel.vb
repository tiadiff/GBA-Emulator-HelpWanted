Partial Public Class GBACore
    Partial Public Class GBA_APU
        Partial Public Class WaveChannel
            Public Enable As Boolean = False
            Public WaveRAM(1)() As Byte
            Private FreqTimer As Integer = 0
            Private FreqReg As Integer = 0
            Private WavePos As Integer = 0
            Private LengthCounter As Integer = 0
            Public NR30 As UShort
            Public NR31 As UShort
            Public NR32 As UShort
            Public NR33 As UShort
            Public NR34 As UShort

            Public Sub New()
                WaveRAM(0) = New Byte(15) {}
                WaveRAM(1) = New Byte(15) {}
            End Sub

            ' Il bit 6 sceglie il banco in riproduzione; la CPU vede quello opposto.
            ' In modalità a 64 campioni i banchi si alternano a metà ciclo.
            Private ReadOnly Property PlayBank As Integer
                Get
                    Dim bank As Integer = (NR30 >> 6) And 1
                    If Enable AndAlso (NR30 And &H20) <> 0 Then bank = bank Xor (WavePos >> 5)
                    Return bank
                End Get
            End Property

            Public Sub WriteRAM(offset As Integer, value As Byte)
                WaveRAM(PlayBank Xor 1)(offset) = value
            End Sub

            Public Function ReadRAM(offset As Integer) As Byte
                Return WaveRAM(PlayBank Xor 1)(offset)
            End Function

            Friend Sub WritePeriod(value As UShort)
                NR33 = value And &HFFUS
                NR34 = (value >> 8) And &H47US
                FreqReg = value And &H7FFUS
                If (value And &H8000US) <> 0 AndAlso (NR30 And &H80US) <> 0 Then Trigger()
            End Sub

            Friend Sub ReloadLength()
                LengthCounter = 256 - (NR31 And &HFF)
            End Sub

            Public Sub Reset()
                Enable = False
                WavePos = 0
                FreqTimer = 0
                FreqReg = 0
                LengthCounter = 0
            End Sub

            Public Sub Trigger()
                Enable = True
                FreqReg = (NR33 And &HFF) Or ((NR34 And 7) << 8)
                FreqTimer = (2048 - FreqReg) * 8
                WavePos = 0
                If LengthCounter = 0 Then LengthCounter = 256
            End Sub

            Public Sub StepChannel(cycles As Integer)
                If Not Enable Then Return
                FreqTimer -= cycles
                While FreqTimer <= 0
                    FreqTimer += (2048 - FreqReg) * 8
                    Dim maxPos = If((NR30 And &H20) <> 0, 64, 32)
                    WavePos = (WavePos + 1) Mod maxPos
                End While
            End Sub

            Public Sub ClockLength()
                If Not Enable Then Return
                Dim lengthEnable = (NR34 And &H40) <> 0
                If lengthEnable AndAlso LengthCounter > 0 Then
                    LengthCounter -= 1
                    If LengthCounter = 0 Then Enable = False
                End If
            End Sub

            Public Function GetSample() As Single
                If Not Enable Then Return 0
                Dim packed = WaveRAM(PlayBank)((WavePos And 31) >> 1)
                Dim sample As Integer = If((WavePos And 1) = 0, packed >> 4, packed And 15)
                If (NR32 And &H80) <> 0 Then Return ((sample * 3) >> 2) - 6
                Dim level As Integer = (NR32 >> 5) And 3
                If level = 0 Then Return 0
                Return (sample - 8) >> (level - 1)
            End Function
        End Class
    End Class
End Class
