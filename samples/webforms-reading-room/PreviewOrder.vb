Imports System.Web

Namespace ReadingRoom
    Public Class PreviewOrder
        Implements IHttpHandler

        Public Sub ProcessRequest(context As HttpContext) Implements IHttpHandler.ProcessRequest
            context.Response.ContentType = "text/plain"
            If context.Request.HttpMethod <> "POST" Then
                context.Response.StatusCode = 405
                Return
            End If
            Select Case context.Request.Form("shelves")
                Case "maps,atlas", "atlas,maps"
                    context.Response.Write("Shelf order previewed")
                Case Else
                    context.Response.StatusCode = 400
            End Select
        End Sub

        Public ReadOnly Property IsReusable As Boolean Implements IHttpHandler.IsReusable
            Get
                Return False
            End Get
        End Property
    End Class
End Namespace
