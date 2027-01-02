# Reading room rendering fixture

This synthetic VB.NET WebForms page previews the order of two library shelves. It exercises three ways a WebForms application can define what appears on screen. The source is the reference for the intended UI. The accompanying check verifies specific static evidence in a TraceMap scan.

| Pattern | Source landmarks | What to compare with the scan |
| --- | --- | --- |
| Inline JavaScript | In `Shelves.aspx`, ASP.NET AJAX calls `pageLoad`, which calls `wireShelfSorting`. The same script contains bare ASPX output in a variable initializer and a function argument. A checkbox enables jQuery UI sorting. An update reads the ordered `data-shelf` values and posts the `shelves` field. The success and error callbacks update an output element through the bundled helper. | Check the bundle declaration, member, page reference, source span for the sortable update registration, its link to the literal POST, callback kinds, and link to `PreviewOrder.ProcessRequest`. The request fact alone cannot establish which DOM event triggered it or what changed on screen. |
| HTML built as a string | In `ShelfCards.vb`, `Render` writes the `ShelfMarkup` property. A loop builds one list with two children. The atlas branch emits a strong element and the maps branch emits a span. JavaScript consumes the list ID and both data attributes. | Compare the getter body with the conditional tree and the selectors in the page. A method body alone cannot establish the rendered tree. |
| Controls assembled across methods | In `DeskNotice.vb`, initialization attaches an aside, a helper adds its heading, and pre-render appends a paragraph and registers a startup script. The script sets an attribute on the aside. | Check the compiled method bodies and startup API call. Reconstructing the parent-child relationships and the script's DOM mutation requires additional evidence. |

## Reproduce

From the repository root, run the following commands with the .NET SDK, Python 3, and a fresh temporary output directory. The fixture targets .NET Framework 4.8. The Debug build supplies the assembly whose IL is examined.

```sh
sample=samples/webforms-reading-room
out=$(mktemp -d)
dotnet build "$sample/ReadingRoom.vbproj" -c Debug -warnaserror
dotnet run --project src/dotnet/TraceMap.Cli -- scan --repo "$sample" \
  --project ReadingRoom.vbproj --out "$out/scan" \
  --compiled-input "$PWD/$sample/bin/Debug/net48/ReadingRoom.dll" --il-body-evidence
python3 scripts/verify_reading_room_scan.py "$out/scan"
```

The static scan reads the page and compiled fixture without running ASP.NET or installing the browser libraries. The page references the jQuery and jQuery UI versions pinned in `package.json`. This scan supplies the assembly directly and omits a compiled binding receipt and framework dependencies. Consult the manifest for compiled coverage gaps. The check follows the request fact ID into the semantic handler fact and tests positive evidence only, so additional future extraction can improve coverage.
