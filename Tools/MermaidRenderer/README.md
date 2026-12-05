# Offline Mermaid renderer

The UWP client packages Mermaid 12.2.0. No CDN, network fetch, diagram link,
user-supplied configuration, external font or SVG script is needed. The local
WebView converts a sanitized SVG to a bounded PNG. Native XAML displays the PNG
and removes the WebView. Incomplete streaming fences remain source code.
The PNG retains alpha transparency and the measured SVG bounds include labels
and pie legends. Its initial native size fits both the message content width and
a 520-DIP height, preserving the full aspect ratio. Zoom out/in and Fit controls
remain available with a 10%-800% range relative to that initial fit.

Successful previews are cached in the app's local cache, keyed by SHA-256 of the
renderer revision, account scope, theme and source. This stores only the PNG and
dimensions. Entries expire after 30 days, with at most 64 entries / 64 MiB.
Corrupt or unavailable entries fall back to rendering. Settings > Storage >
Clear image cache also clears these previews.
Completed Mermaid blocks also accept an EOF close or a two-backtick closing
typo; ordinary code blocks retain their literal CommonMark fence behavior.

Rebuild with Node.js 22.18 or newer:

```powershell
cd Tools/MermaidRenderer
npm ci --ignore-scripts
npm run build
```

`package-lock.json` pins dependencies. `Assets/Mermaid/vendor.json` records the
bundle hash and version; `THIRD-PARTY-NOTICES.txt` contains upstream licenses.
`compatibility.js` supplies the stylesheet constructor and DOM root APIs absent
from EdgeHTML. Babel and core-js provide language/runtime compatibility.
Native rendering uses solid node outlines and strips SVG shadow filters because
EdgeHTML's PNG rasterizer can otherwise hide dark-theme node shapes. The native
QA checks visible outline pixels in both themes, as well as valid image objects.

Run the actual UWP renderer independently of the production identity:

```powershell
powershell -NoProfile -ExecutionPolicy Bypass -File Tests/RunNativeDiagramQa.ps1 -Build -Run
```

The QA identity has zero capabilities and uses only its own local storage. It
links the production Markdown parser, renderer and Google path controls. It
exercises complete Markdown messages, including the reported Chinese pie chart
with a short closing fence, trailing prose, EOF fences and rejected directives
in both themes. It requests a finite background
execution lease so Windows suspension cannot be mistaken for a renderer timeout.
The launch result prints the result JSON location. Increment the QA manifest
version before registering changed package contents. It does not close or replace
the production client, authenticate, contact a server or execute model tools.

`qa.html` is a convenient modern-browser preview, while UWP/EdgeHTML runtime
evidence comes from the native QA app. Physical Windows Phone rendering and
production account interactions remain separate acceptance checks.
