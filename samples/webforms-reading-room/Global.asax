<%@ Application Language="VB" %>
<script runat="server">
    Sub Application_Start(sender As Object, e As EventArgs)
        ReadingRoom.BundleConfig.RegisterBundles(System.Web.Optimization.BundleTable.Bundles)
    End Sub
</script>
