<%@ Page Language="VB" %>
<%@ Import Namespace="System.Web.Optimization" %>
<%@ Register TagPrefix="room" Namespace="ReadingRoom" Assembly="ReadingRoom" %>
<!DOCTYPE html>
<html><head runat="server"><title>Reading room shelves</title></head><body>
<form runat="server">
    <asp:ScriptManager ID="PageScripts" runat="server" />
    <label><input type="checkbox" id="enable-sort" /> Enable shelf sorting</label>
    <room:ShelfCards runat="server" ID="CardList" />
    <room:DeskNotice runat="server" ID="Notice" />
    <output id="shelf-status"></output>
</form>
<script src="node_modules/jquery/dist/jquery.min.js"></script>
<script src="node_modules/jquery-ui-dist/jquery-ui.min.js"></script>
<%: Scripts.Render("~/bundles/shelves") %>
<script type="text/javascript">
function pageLoad() {
    wireShelfSorting();
}

function wireShelfSorting() {
    var shelfLimit = <%= 2 + 1 %>;
    var visibleCount = Math.min(shelfLimit, <%= 1 + 1 %>);
    var list = $("#shelf-list");
    var toggle = $("#enable-sort");
    list.sortable({
        disabled: visibleCount < 2 || !toggle.prop("checked"),
        update: function () {
            var order = list.children("[data-shelf]").map(function () {
                return this.getAttribute("data-shelf");
            }).get();
            $.ajax({
                url: "PreviewOrder.ashx",
                type: "POST",
                data: { shelves: order.join(",") },
                success: function (message) { showShelfStatus(message); },
                error: function () { showShelfStatus("Preview unavailable"); }
            });
        }
    });
    toggle.off("change.shelf").on("change.shelf", function () {
        list.sortable("option", "disabled", !this.checked);
    });
}
</script>
</body></html>
