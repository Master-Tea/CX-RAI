# Third-party notices for CX RAI 1.8.39 and RAI Web 0.13.38

Both Settings > About surfaces now end with a disclosure that is collapsed by
default. Expanding it loads a searchable component inventory. A selected
component exposes its official source and full license/copyright documents.
The CX RAI copy is packaged for offline reading and uses Windows 10 native
Button, ListView, ComboBox and compatible ContentDialog controls. The Web copy
uses native HTML details/summary, renders legal text with textContent, and has a
separate complete viewer at `third-party-notices.html`.

## Inventory boundaries

| Product | Records | Scope |
| --- | ---: | --- |
| CX RAI | 198 | Restored NuGet SDK/runtime closure across the supported targets, including reference/build packages |
| CX RAI | 118 | Offline Mermaid renderer's pinned production lock closure, including transitive packages and type packages recorded in that closure |
| CX RAI | 1 | Google Material Symbols, pinned to the source commit recorded with the SVG assets |
| CX RAI | 3 | Self-contained installer .NET and Windows Desktop runtime 8.0.28, plus the Windows distribution terms |
| RAI Web | 213 | Exact production npm lock entries, including transitive and native build dependencies retained in the production lock closure |
| RAI Web | 5 | Browser packages already covered by the vendored asset provenance/integrity gate |
| RAI Web | 3 | Elms Sans, Noto Sans SC and Noto Sans TC font assets, with SIL OFL 1.1 copyright statements |
| RAI Web | 3 | Hosted Node.js 24.16.0 runtime, SQLite embedded in sqlite3, and OpenBSD bcrypt/Blowfish embedded in bcrypt |
| RAI Desktop / Local Agent | 512 | Unique Cargo lock entries across the two optional products, including build and target-specific crates; this is not a claim that all 512 execute on every Web request |

There are **320 CX RAI records / 73 deduplicated notice documents** and **736 RAI
Web records / 437 deduplicated notice documents**. Different versions and nested
npm package locations remain separate records. These counts describe the input
lockfiles, not just direct dependencies. npm dev-only tools are excluded from the
RAI Web production inventory. CXRAIHelper and CXRAIHelperAdmin reference system
Windows/.NET Framework components and introduce no additional NuGet packages.

## Specific corrections

* The three Web font families had no packaged OFL text. Their upstream copyright
  and full OFL documents are now included. The pinned Google Fonts source commit
  and hashes of the actual shipped font files are recorded.
* bcrypt's top-level MIT notice does not cover all its embedded native source
  notices. The OpenBSD bcrypt and Blowfish copyright, ISC/BSD terms and required
  Niels Provos acknowledgement are retained in full.
* The SQLite source header's public-domain disclaimer and blessing are retained.
* Win2D's old NuGet EULA link redirects to an unrelated documentation page. The
  package's `Win2d.githash.txt` identifies its exact source commit; the MIT license
  from that commit is included. Microsoft SDK/runtime distribution terms are
  separately retained rather than labelling every Microsoft binary as MIT.
* The 23 historical `CX RAI/Assets/File icon/*.png` files had no verified source
  grant. This release stops packaging them and replaces all consumers with
  Windows-provided Segoe MDL2 file-category glyphs. Historical source files are
  retained for repository history; retaining a file does not establish a license
  grant.
* Brand names and provider logos are identified as their owners' marks. Neither
  this inventory nor the application's own license purports to grant trademark
  rights or relabel provider assets as MIT.

## Reproduction and release gates

For CX RAI, after a matching NuGet restore:

```powershell
python Tools/GenerateThirdPartyNotices.py --assets <restored-project.assets.json>
python Tools/VerifyThirdPartyNotices.py
python Tools/GenerateThirdPartyNotices.py --check
```

The first command refreshes a portable snapshot of package names, versions,
targets and package SHA-512 values. It deliberately excludes machine paths.
Official downloaded legal documents are pinned by
`Tools/ThirdParty/legal-source-lock.json`; a changed document requires explicit
review. The installer runtime record must be refreshed when the published
self-contained runtime version changes.

For RAI Web, after `npm ci` using the committed lockfile:

```powershell
python scripts/generate-third-party-notices.py
npm run test:third-party-licenses
python scripts/generate-third-party-notices.py --check
```

The Python generator requires Python 3.11+. It downloads source crates from the
official registry, checks every archive against Cargo.lock SHA-256, and reads
upstream license files without extracting source trees into the repository.
Crates that omitted a license file are resolved from their published source
commit, or retain their published author/license declaration plus the complete
SPDX license text. Registry archives remain in the OS temporary cache. Full
license text and provenance are committed; node_modules and archives are not.

The Node gate runs offline and verifies the complete npm/Cargo/browser/font
coverage, exact versions, source URLs, legal-document checksums, and default
collapsed UI. It is included in the formal Web audit. New UI assets and the
manifest are part of the service worker cache; complete documents load and cache
on demand, so opening chat does not download hundreds of licenses. The standalone
viewer cannot overwrite the cached chat shell.

Lockfile/input digests use canonical LF line endings so Windows and Linux agree.
Legal document hashes refer to the original committed bytes; Git attributes
disable line-ending transformations and whitespace checks for those upstream
documents. Input inventory changes fail the offline gate until regenerated.

These checks establish the recorded component coverage and preservation of the
included notices. Native XAML compilation, signed-package inclusion and installed
device behavior require their separate build/release checks; a source inventory
alone does not establish installation acceptance or adjudicate trademark rights.
