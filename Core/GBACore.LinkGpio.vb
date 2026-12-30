Partial Public Class GBACore
    Private gpioWire As GpioLink

    Private Shared Function IsLinkGpio(control As UShort) As Boolean
        Return (control And &HC000US) = &H8000US
    End Function

    Private Shared Function DrivenLow(control As UShort) As Integer
        If Not IsLinkGpio(control) Then Return 0
        Return ((CInt(control) >> 4) And 15) And Not CInt(control)
    End Function

    Private Shared Function SiIrqArmed(control As UShort) As Boolean
        ' Mode=GPIO, SI=input, IRQ SI abilitato.
        Return (control And &HC140US) = &H8100US
    End Function

    Private Function ReadLinkControl() As UShort
        Dim ctrl = ReadIO16(&H134)
        If Not IsLinkGpio(ctrl) Then
            If uart IsNot Nothing AndAlso InUartMode() Then Return CUShort((ctrl And &H41F0US) Or multiWire.UartPins(Me))
            If HasNormalLead() AndAlso InNormalMode() Then Return CUShort((ctrl And &H41F0US) Or multiWire.NormalPins(Me))
            If InMultiplayer() Then
                Dim terminals = CInt(ReadMultiControl() And &H0CUS) ' SI e SD hanno ordine invertito in SIOCNT.
                Dim busy = multiDue <> Long.MaxValue OrElse (multiWire IsNot Nothing AndAlso multiWire.TransferActive)
                Dim lines = If(busy, 0, 1) Or ((terminals And 8) >> 2) Or (terminals And 4) Or 8
                Return CUShort((ctrl And &H41F0US) Or lines)
            End If
            Return ctrl And &HC000US
        End If
        Dim outputs = (CInt(ctrl) >> 4) And 15
        Dim externalLow = If(gpioWire Is Nothing, 0, gpioWire.IncomingLow(Me))
        ' Gli ingressi scollegati sono tirati alti; le uscite rileggono il latch.
        Dim pins = (CInt(ctrl) And outputs) Or (15 And Not outputs And Not externalLow)
        Return CUShort((ctrl And &HC1F0US) Or pins)
    End Function

    Private Sub WriteLinkControl(value As UShort)
        Dim old = ReadIO16(&H134)
        Dim wasMulti = InMultiplayer()
        Dim ctrl = CUShort(value And &HC1FFUS)
        If uart IsNot Nothing AndAlso InUartMode() AndAlso Not UartSelected(ctrl, ReadIO16(&H128)) Then multiWire.ResetUart(Me)
        If HasNormalLead() Then
            Dim nowNormal = NormalSelected(ctrl, ReadIO16(&H128))
            If InNormalMode() AndAlso Not nowNormal Then multiWire.AbortNormal(Me)
            If Not InNormalMode() AndAlso nowNormal Then StoreSio(&H128, CUShort(ReadIO16(&H128) And &H5F0BUS))
        End If
        IO(&H134) = CByte(ctrl And &HFFUS)
        IO(&H135) = CByte(ctrl >> 8)
        SerialModeChanged(wasMulti)
        If uart IsNot Nothing AndAlso InUartMode() Then multiWire.RefreshUart(Me)
        If gpioWire IsNot Nothing Then gpioWire.Changed(Me, old, ctrl)
    End Sub

    ' Banco locale, senza rete. Collegare/scollegare a core fermi; eseguire
    ' entrambi i peer sullo stesso thread. I pin dipendono dai due veri latch IO,
    ' non da una coda di pacchetti o dal passaggio di un frame.
    Public NotInheritable Class GpioLink
        Implements IDisposable
        Private first As GBACore
        Private second As GBACore

        Private Sub New(a As GBACore, b As GBACore)
            ArgumentNullException.ThrowIfNull(a)
            ArgumentNullException.ThrowIfNull(b)
            If a.gpioWire IsNot Nothing OrElse b.gpioWire IsNot Nothing OrElse
                a.multiWire IsNot Nothing OrElse b.multiWire IsNot Nothing OrElse
                a.joyHost IsNot Nothing OrElse b.joyHost IsNot Nothing Then
                Throw New InvalidOperationException("Porta GPIO già collegata.")
            End If
            first = a
            second = b
            a.gpioWire = Me
            b.gpioWire = Me
        End Sub

        Public Shared Function Connect(a As GBACore, b As GBACore) As GpioLink
            If a Is b Then Throw New ArgumentException("Usare Loopback per un solo core.")
            Return New GpioLink(a, b)
        End Function

        Public Shared Function Loopback(core As GBACore) As GpioLink
            Return New GpioLink(core, core)
        End Function

        Friend Function IncomingLow(node As GBACore) As Integer
            Dim peer = If(node Is first, second, first)
            Dim low = DrivenLow(peer.ReadIO16(&H134))
            ' Cablaggio modello: SO <-> SI. Fra due core anche SC-SC e SD-SD.
            Dim crossed = ((low And 8) >> 1) Or ((low And 4) << 1)
            Return If(first Is second, crossed, crossed Or (low And 3))
        End Function

        Friend Sub Changed(sender As GBACore, old As UShort, current As UShort)
            ' Solo l'uscita SO remota che passa da alta/rilasciata a bassa
            ' genera un fronte sull'ingresso SI. Abilitare IRQ su un livello
            ' già basso o riscrivere lo stesso latch non produce eventi.
            If (DrivenLow(old) And 8) <> 0 OrElse (DrivenLow(current) And 8) = 0 Then Return
            Dim peer = If(sender Is first, second, first)
            If peer Is sender AndAlso Not SiIrqArmed(old) Then Return
            If SiIrqArmed(peer.ReadIO16(&H134)) Then peer.RequestInterrupt(&H80, peer.masterClock)
        End Sub

        Public Sub Dispose() Implements IDisposable.Dispose
            If first Is Nothing Then Return
            first.gpioWire = Nothing
            second.gpioWire = Nothing
            first = Nothing
            second = Nothing
        End Sub
    End Class
End Class
