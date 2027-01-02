Imports System.Text
Imports System.Web.UI

Namespace ReadingRoom
    Public Class ShelfCards
        Inherits Control

        Public ReadOnly Property ShelfMarkup As String
            Get
                Dim html As New StringBuilder("<ul id=""shelf-list"">")
                For Each shelf In {"atlas", "maps"}
                    html.Append("<li data-shelf=""").Append(shelf).Append(""">")
                    If shelf = "atlas" Then
                        html.Append("<strong>Atlas collection</strong>")
                    Else
                        html.Append("<span>Map collection</span>")
                    End If
                    html.Append("</li>")
                Next
                Return html.Append("</ul>").ToString()
            End Get
        End Property

        Protected Overrides Sub Render(writer As HtmlTextWriter)
            writer.Write(ShelfMarkup)
        End Sub
    End Class
End Namespace
