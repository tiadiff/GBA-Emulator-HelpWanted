Imports System.IO

Partial Public Class GBACore
    Private cartridgeBytes As Integer
    ' Le vecchie versioni potevano salvare una EEPROM piccola dentro 8 KiB.
    ' Solo il primo comando valido può correggere questa ambiguità.
    Private eepromUnprobedImage As Boolean
    Private eepromSize As Integer
    Private eepromCursor As Integer = 68
    Private eepromReadyAt As Long
    Private Const EepromWriteClocks As Integer = 108368 ' circa 6,46 ms a 16,78 MHz

    ' La geometria viene dal file batteria o dal primo comando DMA valido,
    ' mai dai dati memorizzati. Una bassa pagina può appartenere a entrambi i chip.
    Public ReadOnly Property EepromCapacity As Integer
        Get
            Return eepromSize
        End Get
    End Property

    Private Function IsEepromPort(address As UInteger) As Boolean
        Return CartBackupType = BackupMediaType.EEPROM AndAlso (address >> 24) = &HD AndAlso
               (cartridgeBytes <= &H1000000 OrElse address >= &HDFFFF00UI)
    End Function

    Private Shared Function EepromCommandLength(count As Integer) As Boolean
        Return count = 9 OrElse count = 17 OrElse count = 73 OrElse count = 81
    End Function

    Private Sub AcceptEepromCommand(bits As Byte())
        If masterClock < eepromReadyAt OrElse bits(0) <> 1 OrElse bits(bits.Length - 1) <> 0 Then Return
        Dim reading = bits(1) = 1
        Dim width = bits.Length - If(reading, 3, 67)
        If width <> 6 AndAlso width <> 14 Then Return
        Dim size = If(width = 6, 512, 8192)
        If eepromSize <> 0 AndAlso size <> eepromSize AndAlso Not eepromUnprobedImage Then Return
        eepromUnprobedImage = False
        Dim page As Integer = 0
        For i = 2 To 1 + width
            page = (page << 1) Or bits(i)
        Next
        eepromSize = size
        EEPROMAddress = (page * 8) And (size - 1)
        If reading Then
            eepromCursor = 0
        Else
            For i = 0 To 7
                Dim data As Integer = 0
                For j = 0 To 7
                    data = (data << 1) Or bits(2 + width + 8 * i + j)
                Next
                EEPROMData(EEPROMAddress + i) = CByte(data)
            Next
            eepromCursor = 68
            eepromReadyAt = masterClock + EepromWriteClocks
            BatteryModified = True
        End If
    End Sub

    Private Function EepromOutput() As UShort
        If masterClock < eepromReadyAt OrElse eepromCursor < 4 Then Return 0
        If eepromCursor >= 68 Then Return 1
        Dim bit = eepromCursor - 4
        Return CUShort((EEPROMData(EEPROMAddress + (bit >> 3)) >> (7 - (bit And 7))) And 1)
    End Function

    Private Sub TransferCartridge(state As StateStream)
        state.Tag(&H31545243UI) ' CRT1
        state.Field(eepromSize)
        state.Field(eepromUnprobedImage)
        state.Field(eepromCursor)
        state.Field(eepromReadyAt)
        If (eepromSize <> 0 AndAlso eepromSize <> 512 AndAlso eepromSize <> 8192) OrElse
            (eepromUnprobedImage AndAlso eepromSize <> 8192) OrElse
            eepromCursor < 0 OrElse eepromCursor > 68 OrElse eepromReadyAt < 0 OrElse
            EEPROMAddress < 0 OrElse (EEPROMAddress And 7) <> 0 OrElse
            EEPROMAddress > If(eepromSize = 0, EEPROMData.Length, eepromSize) - 8 Then
            Throw New InvalidDataException("Stato EEPROM non valido.")
        End If
        rtc.Transfer(state, ClockSource)
    End Sub
End Class
