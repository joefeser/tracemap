Imports System.Web.UI
Imports System.Web.UI.HtmlControls

Namespace ReadingRoom
    Public Class DeskNotice
        Inherits Control

        Private ReadOnly panel As New HtmlGenericControl("aside")

        Protected Overrides Sub OnInit(e As EventArgs)
            MyBase.OnInit(e)
            panel.Attributes("class") = "desk-notice"
            Controls.Add(panel)
            AddHeading()
        End Sub

        Private Sub AddHeading()
            Dim title As New HtmlGenericControl("h2")
            title.InnerText = "Reading desk"
            panel.Controls.Add(title)
        End Sub

        Protected Overrides Sub OnPreRender(e As EventArgs)
            MyBase.OnPreRender(e)
            Dim hint As New HtmlGenericControl("p")
            hint.Attributes("data-role") = "sort-hint"
            hint.InnerText = "Enable sorting to preview a shelf order."
            panel.Controls.Add(hint)
            RegisterHint()
        End Sub

        Private Sub RegisterHint()
            Page.ClientScript.RegisterStartupScript(Me.GetType(), "desk-ready",
                "document.querySelector('.desk-notice').setAttribute('data-ready','yes');", True)
        End Sub
    End Class
End Namespace
