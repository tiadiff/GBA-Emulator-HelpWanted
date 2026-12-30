Imports System.IO

Partial Public Class GBACore
    Partial Public NotInheritable Class MultiplayerCable
        ' Solo i checkpoint UART (v3) includono le due FIFO e i clock TX/RX.
        ' Gli istanti sono relativi al confine comune, in frazioni di clock ARM.
        Private Shared Function UartDelay(deadline As Long, origin As Long) As Long
            Return If(deadline = Long.MaxValue, -1L, deadline - origin)
        End Function

        Private Shared Sub WriteUartQueue(writer As BinaryWriter, data As Queue(Of Byte))
            writer.Write(CByte(data.Count))
            writer.Write(data.ToArray())
        End Sub

        Private Shared Sub ReadUartQueue(reader As BinaryReader, data As Queue(Of Byte))
            Dim count = CInt(reader.ReadByte())
            If count > 4 Then Throw New InvalidDataException("Coda UART non valida.")
            For i = 1 To count
                data.Enqueue(reader.ReadByte())
            Next
        End Sub

        Private Shared Function ReadUartDelay(reader As BinaryReader) As Long
            Dim delay = reader.ReadInt64()
            If delay <> -1 AndAlso delay <= 0 Then Throw New InvalidDataException("Scadenza UART non valida.")
            Return If(delay = -1, Long.MaxValue, delay)
        End Function

        Private Shared Sub WriteUartPort(writer As BinaryWriter, p As UartPort, origin As Long)
            WriteUartQueue(writer, p.Outgoing)
            WriteUartQueue(writer, p.Incoming)
            writer.Write(CByte(If(p.Fault, 1, 0) Or If(p.RxBad, 2, 0)))
            writer.Write(p.TxFrame)
            writer.Write(CByte(p.TxIndex))
            writer.Write(CByte(p.TxLength))
            writer.Write(p.TxPeriod)
            writer.Write(UartDelay(p.TxAt, origin))
            writer.Write(CByte(p.RxPhase + 1))
            writer.Write(CByte(p.RxWidth))
            writer.Write(CByte(p.RxParity))
            writer.Write(p.RxPeriod)
            writer.Write(p.RxValue)
            writer.Write(UartDelay(p.RxAt, origin))
        End Sub

        Private Shared Function ReadUartPort(reader As BinaryReader) As UartPort
            Dim p As New UartPort()
            ReadUartQueue(reader, p.Outgoing)
            ReadUartQueue(reader, p.Incoming)
            Dim flags = reader.ReadByte()
            If flags > 3 Then Throw New InvalidDataException("Flag UART non validi.")
            p.Fault = (flags And 1) <> 0
            p.RxBad = (flags And 2) <> 0
            p.TxFrame = reader.ReadUInt16()
            p.TxIndex = reader.ReadByte()
            p.TxLength = reader.ReadByte()
            p.TxPeriod = reader.ReadInt32()
            p.TxAt = ReadUartDelay(reader)
            p.RxPhase = CInt(reader.ReadByte()) - 1
            p.RxWidth = reader.ReadByte()
            p.RxParity = reader.ReadByte()
            p.RxPeriod = reader.ReadInt32()
            p.RxValue = reader.ReadByte()
            p.RxAt = ReadUartDelay(reader)
            Return p
        End Function

        Private Shared Sub CheckUartPort(c As GBACore, p As UartPort, origin As Long, lead As Long)
            Dim control = c.ReadIO16(&H128), selected = c.InUartMode()
            Dim fifo = (control And &H100US) <> 0, capacity = If(fifo, 4, 1)
            Dim ok = p.Incoming.Count <= capacity AndAlso p.Outgoing.Count <= capacity
            If Not selected Then
                ok = ok AndAlso Not p.Fault AndAlso p.Incoming.Count = 0 AndAlso p.Outgoing.Count = 0
            Else
                ok = ok AndAlso (control And &H8070US) = 0
            End If
            Dim tx = UartDelay(p.TxAt, origin), rx = UartDelay(p.RxAt, origin)
            If p.TxLength = 0 Then
                ok = ok AndAlso p.TxAt = Long.MaxValue AndAlso p.TxFrame = 0 AndAlso p.TxIndex = 0 AndAlso p.TxPeriod = 0
            Else
                ok = ok AndAlso selected AndAlso Not c.IsStopped AndAlso (control And &H400US) <> 0 AndAlso
                     (fifo OrElse p.Outgoing.Count = 0) AndAlso p.TxLength >= 9 AndAlso p.TxLength <= 11 AndAlso
                     p.TxIndex >= 0 AndAlso p.TxIndex < p.TxLength AndAlso (p.TxFrame And 1) = 0 AndAlso
                     (CInt(p.TxFrame) >> (p.TxLength - 1)) = 1 AndAlso UartPeriods.Contains(p.TxPeriod) AndAlso
                     tx > 0 AndAlso tx <= lead * UartScale + p.TxPeriod
            End If
            If p.RxPhase = -1 Then
                ok = ok AndAlso p.RxAt = Long.MaxValue AndAlso p.RxWidth = 0 AndAlso p.RxParity = 0 AndAlso
                     p.RxPeriod = 0 AndAlso p.RxValue = 0 AndAlso Not p.RxBad
            Else
                Dim stopPhase = p.RxWidth + If(p.RxParity = 0, 1, 2)
                ok = ok AndAlso selected AndAlso Not c.IsStopped AndAlso (control And &H800US) <> 0 AndAlso
                     (p.RxWidth = 7 OrElse p.RxWidth = 8) AndAlso p.RxParity >= 0 AndAlso p.RxParity <= 2 AndAlso
                     p.RxPhase >= 0 AndAlso p.RxPhase <= stopPhase AndAlso
                     (Not p.RxBad OrElse (p.RxParity <> 0 AndAlso p.RxPhase = stopPhase)) AndAlso
                     CInt(p.RxValue) < (1 << Math.Clamp(p.RxPhase - 1, 0, p.RxWidth)) AndAlso
                     UartPeriods.Contains(p.RxPeriod) AndAlso rx > 0 AndAlso rx <= lead * UartScale + p.RxPeriod
            End If
            If Not ok Then Throw New InvalidDataException("Stato UART incompatibile con il GBA.")
        End Sub
    End Class
End Class
