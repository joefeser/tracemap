Imports System.Web.Optimization

Namespace ReadingRoom
    Public Module BundleConfig
        Public Sub RegisterBundles(bundles As BundleCollection)
            bundles.Add(New ScriptBundle("~/bundles/shelves").Include("~/Scripts/status.js"))
        End Sub
    End Module
End Namespace
