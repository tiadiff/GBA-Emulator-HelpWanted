Imports System.IO

Partial Public Class GBACore
    Partial Public NotInheritable Class CartridgeExchange
        ' A seat refers to a particular validated snapshot, not just a mutable filename.
        Public NotInheritable Class TeamSeat
            Public ReadOnly Property Source As CartridgeExchange
            Public ReadOnly Property Info As SeatInfo

            Friend Sub New(source As CartridgeExchange, info As SeatInfo)
                Me.Source = source
                Me.Info = info
            End Sub
        End Class

        Public Function SelectForTeam(number As Integer) As TeamSeat
            Return New TeamSeat(Me, Describe(number))
        End Function

        ' No emulator is started and no raw files are materialised. The order of
        ' the records, not the number printed in the source bank, is the new order.
        Public Shared Function ComposeTeam(newArchive As String, ParamArray slots As TeamSeat()) As CartridgeExchange
            ArgumentNullException.ThrowIfNull(slots)
            If slots.Length < 2 OrElse slots.Length > 4 Then Throw New ArgumentException("Scegli da due a quattro posti per la nuova squadra.", NameOf(slots))
            Dim destination = CartridgeBank.BankPath(newArchive)
            Dim comparer = StringComparer.OrdinalIgnoreCase
            Dim origins As New Dictionary(Of String, HashSet(Of Integer))(comparer)
            Dim snapshots As New HashSet(Of CartridgeExchange)()
            Dim selected(slots.Length - 1) As CartridgeBank.Entry
            For i = 0 To slots.Length - 1
                Dim item = slots(i)
                ArgumentNullException.ThrowIfNull(item)
                Dim source = item.Source, number = item.Info.Number
                If comparer.Equals(source.location, destination) Then Throw New IOException("Una squadra deve avere un nome diverso dagli archivi sorgente.")
                Dim numbers As HashSet(Of Integer) = Nothing
                If Not origins.TryGetValue(source.location, numbers) Then
                    numbers = New HashSet(Of Integer)()
                    origins.Add(source.location, numbers)
                End If
                If Not numbers.Add(number) Then Throw New ArgumentException($"P{number} di {System.IO.Path.GetFileName(source.location)} è già nella squadra.", NameOf(slots))
                ' Reuse the entire immutable record, including unknown EEPROM geometry or RTC-only media.
                selected(i) = source.Record(number)
                snapshots.Add(source)
            Next
            If Occupied(destination) Then Throw New IOException("Scegli un nuovo nome: la destinazione esiste già.")

            ' Acquire each cooperating bank lease once, in stable order. Validate
            ' EVERY snapshot, even if two different previews refer to the same path.
            Dim paths As New SortedSet(Of String)(origins.Keys, comparer) From {destination}
            Dim leases As New Stack(Of FileStream)()
            Try
                For Each path In paths
                    leases.Push(CartridgeBank.LeaseFile(path))
                Next
                For Each source In snapshots
                    source.CheckUnchanged()
                Next
                Dim data = CartridgeBank.Encode(selected)
                WriteAtomic(destination, data, replace:=False)
                Return New CartridgeExchange(destination, data, selected)
            Finally
                While leases.Count > 0
                    leases.Pop().Dispose()
                End While
            End Try
        End Function
    End Class
End Class
