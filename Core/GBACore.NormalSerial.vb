Partial Public Class GBACore
    ' Stato per endpoint: il registro dati è il vero shift register, non una coda host.
    Private normalBits As Integer
    Private normalOut, normalLaunched As Boolean

    Private Shared Function NormalSelected(rcnt As UShort, control As UShort) As Boolean
        Return (rcnt And &H8000US) = 0 AndAlso (control And &H2000US) = 0
    End Function

    Private Function HasNormalLead() As Boolean
        Return multiWire IsNot Nothing AndAlso multiWire.IsNormalCable
    End Function

    Private Function InNormalMode() As Boolean
        Return NormalSelected(ReadIO16(&H134), ReadIO16(&H128))
    End Function

    Private Function NormalWidth() As Integer
        Return If((IO(&H129) And &H10) = 0, 8, 32)
    End Function

    Private Function NormalData() As UInteger
        If NormalWidth() = 8 Then Return IO(&H12A)
        Return CUInt(ReadIO16(&H120)) Or (CUInt(ReadIO16(&H122)) << 16)
    End Function

    Private Function NormalSO() As Boolean
        If Not InNormalMode() OrElse IsStopped Then Return True ' Il terminale non partecipa.
        Return If(normalBits > 0, normalOut, (IO(&H128) And 8) <> 0)
    End Function

    Private Sub WriteNormalControl(value As UShort, strobeStart As Boolean)
        Dim old = ReadIO16(&H128), oldSO = NormalSO()
        ' Bit 7 è un comando sulla corsia bassa. Cambiare il formato/clock source
        ' interrompe la vecchia parola; una scrittura alta non rigioca uno Start.
        If normalBits <> 0 AndAlso ((old Xor value) And &H1001US) <> 0 Then multiWire.AbortNormal(Me)
        If normalBits <> 0 AndAlso strobeStart AndAlso (value And &H80) = 0 Then multiWire.AbortNormal(Me)
        StoreSio(&H128, CUShort((value And &H5F0BUS) Or If(normalBits <> 0, &H80US, 0US)))
        If normalBits <> 0 OrElse Not strobeStart OrElse (value And &H80US) = 0 OrElse IsStopped Then Return
        If (value And 1) <> 0 AndAlso Not multiWire.StartClock(Me) Then Return
        normalBits = NormalWidth()
        normalOut = oldSO ' Il primo bit dati va su SO solo al primo fronte discendente.
        normalLaunched = False
        IO(&H128) = IO(&H128) Or CByte(&H80)
    End Sub

    Private Sub LaunchNormalBit()
        If normalBits = 0 OrElse IsStopped OrElse Not InNormalMode() Then Return
        normalOut = ((NormalData() >> (NormalWidth() - 1)) And 1UI) <> 0
        normalLaunched = True
    End Sub

    Private Sub SampleNormalBit(incoming As Boolean)
        If Not normalLaunched Then Return
        normalLaunched = False
        Dim word = (NormalData() << 1) Or If(incoming, 1UI, 0UI)
        If NormalWidth() = 8 Then
            IO(&H12A) = CByte(word And &HFFUI)
        Else
            StoreSio(&H120, CUShort(word And &HFFFFUI))
            StoreSio(&H122, CUShort(word >> 16))
        End If
        normalBits -= 1
        If normalBits <> 0 Then Return
        normalOut = False
        IO(&H128) = IO(&H128) And CByte(&H7F)
        If (IO(&H129) And &H40) <> 0 Then RequestInterrupt(&H80, masterClock)
    End Sub

    Partial Public NotInheritable Class MultiplayerCable
        ' Collegamento normale incrociato SI/SO, distinto dal cavo multiplayer.
        ' Il posto P1/P2 non determina chi fornisce SC: lo decide il guest.
        Public ReadOnly Property IsNormalCable As Boolean
            Get
                Return Kind = LocalCableKind.NormalSerial
            End Get
        End Property
        Private normalDriver As GBACore
        Private normalNext As Long = Long.MaxValue
        Private halfPeriod As Integer
        Private clockLow As Boolean

        Public Shared Function ConnectNormal(first As GBACore, second As GBACore) As MultiplayerCable
            Return Attach(first, second, LocalCableKind.NormalSerial)
        End Function

        Friend Function NormalInput(endpoint As GBACore) As Boolean
            Return If(endpoint Is parentCore, childCore, parentCore).NormalSO()
        End Function

        Friend Function NormalPins(endpoint As GBACore) As Integer
            Return If(clockLow, 0, 1) Or 2 Or If(NormalInput(endpoint), 4, 0) Or If(endpoint.NormalSO(), 8, 0)
        End Function

        Friend Function StartClock(endpoint As GBACore) As Boolean
            ' Due sorgenti SC sono un cablaggio non valido. Una seconda richiesta
            ' interna non deve rubare il clock alla transazione già avviata.
            If normalDriver IsNot Nothing Then Return False
            normalDriver = endpoint
            halfPeriod = If((endpoint.IO(&H128) And 2) = 0, 32, 4)
            clockLow = False
            Dim offset = If(endpoint Is parentCore, parentOffset, childOffset)
            normalNext = endpoint.masterClock + offset + halfPeriod
            Return True
        End Function

        Private Sub ReleaseClock()
            normalDriver = Nothing
            normalNext = Long.MaxValue
            halfPeriod = 0
            clockLow = False
            parentCore.normalLaunched = False
            childCore.normalLaunched = False
        End Sub

        Friend Sub AbortNormal(endpoint As GBACore)
            If normalDriver Is endpoint Then ReleaseClock()
            If endpoint.normalBits > 0 Then endpoint.IO(&H128) = endpoint.IO(&H128) And CByte(&H7F)
            endpoint.normalBits = 0
            endpoint.normalOut = False
            endpoint.normalLaunched = False
        End Sub

        Private Sub NormalEdge()
            If Not clockLow Then
                clockLow = True
                parentCore.LaunchNormalBit()
                childCore.LaunchNormalBit()
            Else
                ' Leggere ENTRAMBE le uscite prima di far scorrere uno dei registri:
                ' l'ultimo bit non deve essere sostituito dal livello SO a riposo.
                Dim a = parentCore.NormalSO(), b = childCore.NormalSO()
                parentCore.SampleNormalBit(b)
                childCore.SampleNormalBit(a)
                clockLow = False
                If normalDriver.normalBits = 0 Then
                    exchanges += 1
                    ReleaseClock()
                    Return
                End If
            End If
            normalNext += halfPeriod
        End Sub
    End Class
End Class
