#!/usr/bin/env python3
"""Generate CX RAI's offline third-party inventory and full license documents.

Use --assets path/to/project.assets.json after NuGet restore to refresh the
portable SDK/runtime closure snapshot. --check verifies committed output without
replacing it. Python 3.11+ is required; downloaded legal text is cached in %TEMP%.
"""
from __future__ import annotations

import argparse
import hashlib
import json
import os
from pathlib import Path
import re
import tempfile
import urllib.request
import xml.etree.ElementTree as ET
import zipfile
from html.parser import HTMLParser

ROOT = Path(__file__).resolve().parents[1]
OUTPUT = ROOT / 'CX RAI/Assets/ThirdParty'
SNAPSHOT = ROOT / 'Tools/ThirdParty/native-package-snapshot.json'
SOURCE_LOCK = ROOT / 'Tools/ThirdParty/legal-source-lock.json'
CACHE = Path(tempfile.gettempdir()) / 'rai-native-legal-sources-v1'
records: list[dict] = []
documents: dict[str, bytes] = {}


def download(url: str) -> bytes:
    CACHE.mkdir(exist_ok=True)
    file = CACHE / hashlib.sha256(url.encode()).hexdigest()
    if not file.is_file():
        request = urllib.request.Request(url, headers={'User-Agent': 'CX-RAI-license-generation/1'})
        with urllib.request.urlopen(request, timeout=25) as response:
            value = response.read(4 * 1024 * 1024)
        file.write_bytes(value)
    value = file.read_bytes()
    if SOURCE_LOCK.is_file():
        expected = json.loads(SOURCE_LOCK.read_text()).get(url)
        if expected and hashlib.sha256(value).hexdigest() != expected:
            raise ValueError(f'Official legal document changed; review source lock before regenerating: {url}')
    return value


def document(name: str, value: bytes | str) -> dict:
    data = value.encode('utf-8') if isinstance(value, str) else value
    data.decode('utf-8-sig')
    sha = hashlib.sha256(data).hexdigest()
    relative = f'texts/{sha}.txt'
    documents[relative] = data
    return {'name': name, 'path': relative, 'sha256': sha}


def create_snapshot(assets: Path) -> None:
    data = json.loads(assets.read_text(encoding='utf-8-sig'))
    libraries = []
    for identity, library in sorted(data['libraries'].items()):
        if library['type'] != 'package':
            continue
        name, version = identity.rsplit('/', 1)
        libraries.append({'name': name, 'version': version, 'path': library['path'], 'sha512': library.get('sha512', '')})
    # No absolute package folders, machine paths, timestamps, or project secrets.
    value = {'schemaVersion': 1, 'targets': sorted(data['targets']), 'packages': libraries}
    SNAPSHOT.parent.mkdir(parents=True, exist_ok=True)
    SNAPSHOT.write_text(json.dumps(value, indent=2) + '\n', encoding='utf-8')


class ArticleText(HTMLParser):
    def __init__(self):
        super().__init__()
        self.depth = 0
        self.parts = []

    def handle_starttag(self, tag, attributes):
        if tag in ('main', 'body'):
            self.depth += 1
        if self.depth and tag in ('p', 'li', 'br', 'h1', 'h2', 'h3', 'div'):
            self.parts.append('\n')

    def handle_endtag(self, tag):
        if tag in ('main', 'body'):
            self.depth = max(0, self.depth - 1)

    def handle_data(self, value):
        if self.depth:
            self.parts.append(value)


def add_nuget() -> None:
    snapshot = json.loads(SNAPSHOT.read_text())
    cache = Path(os.environ.get('NUGET_PACKAGES', Path.home() / '.nuget/packages'))
    uwp = cache / 'microsoft.netcore.universalwindowsplatform/6.2.8'
    foundation = cache / 'system.valuetuple/4.5.0'
    foundation_license = document('.NET Foundation MIT LICENSE.TXT', (foundation / 'LICENSE.TXT').read_bytes())
    uwp_documents = [document(name, (uwp / name).read_bytes()) for name in ['LICENSE.TXT', 'THIRD-PARTY-NOTICES.TXT']]
    corefx_notice = document('CoreFX third-party notices', download('https://raw.githubusercontent.com/dotnet/corefx/master/THIRD-PARTY-NOTICES.TXT'))
    for item in snapshot['packages']:
        directory = cache / item['path']
        metadata = ET.parse(next(directory.glob('*.nuspec'))).getroot()
        fields = {node.tag.rsplit('}', 1)[-1]: node.text for node in metadata.iter()
                  if node.tag.rsplit('}', 1)[-1] in ('license', 'licenseUrl', 'projectUrl', 'copyright', 'authors')}
        notices = []
        for file in sorted(directory.iterdir()):
            if file.is_file() and re.match(r'^(?:licen[cs]e|third.party.notices|notice|copying)(?:[._-]|$)', file.name, re.I):
                notices.append(document(file.name, file.read_bytes()))
        name = item['name']
        expression = fields.get('license') or 'See included distribution terms'
        source = fields.get('projectUrl') or f'https://www.nuget.org/packages/{name}/{item["version"]}'
        if not source.startswith('https://'):
            source = f'https://www.nuget.org/packages/{name}/{item["version"]}'
        if name == 'Win2D.uwp':
            commit = (directory / 'Win2d.githash.txt').read_text().strip()
            source = f'https://github.com/microsoft/Win2D/tree/{commit}'
            notices.append(document('Win2D LICENSE.txt (published package source commit)', download(f'https://raw.githubusercontent.com/microsoft/Win2D/{commit}/LICENSE.txt')))
            expression = 'MIT'
        elif name == 'ZXing.Net':
            notices.append(document('Apache License 2.0', download('https://www.apache.org/licenses/LICENSE-2.0.txt')))
            notices.append(document('Package copyright and authors', json.dumps(fields, ensure_ascii=False, indent=2)))
        elif not notices:
            if name.lower().startswith('microsoft.net.native'):
                notices.extend(uwp_documents)
            else:
                # Old framework reference/runtime packages point at Microsoft's
                # central licensing page rather than shipping a LICENSE file.
                # Keep their own metadata and both source and SDK distribution
                # terms; do not relabel all Microsoft binaries as MIT.
                notices.extend([foundation_license, corefx_notice, *uwp_documents])
            notices.append(document('Original package license metadata', json.dumps(fields, ensure_ascii=False, indent=2)))
        records.append({
            'id': f'nuget-{name.lower()}-{item["version"]}', 'name': name, 'version': item['version'],
            'license': expression, 'source': source, 'scope': 'nuget', 'packageSha512': item['sha512'],
            'notices': notices,
        })


def add_renderer() -> None:
    directory = ROOT / 'CX RAI/Assets/Mermaid'
    original = (directory / 'THIRD-PARTY-NOTICES.txt').read_text(encoding='utf-8')
    headers = list(re.finditer(r'^node_modules/(\S+) ([^\n]+)\n(https://[^\n]+)\n', original, re.M))
    lock = json.loads((ROOT / 'Tools/MermaidRenderer/package-lock.json').read_text())
    packages = {location[len('node_modules/'):]: item for location, item in lock['packages'].items() if location and not item.get('dev')}
    if len(headers) != len(packages):
        raise ValueError('Mermaid notices do not cover the renderer lockfile')
    for index, match in enumerate(headers):
        name, version, source = match.groups()
        item = packages[name]
        if item['version'] != version:
            raise ValueError(f'Rebuild renderer notices: {name}')
        body = original[match.end():headers[index + 1].start() if index + 1 < len(headers) else len(original)].strip() + '\n'
        if len(body) < 150:
            raise ValueError(f'Incomplete renderer license: {name}')
        records.append({
            'id': 'renderer-' + hashlib.sha256(name.encode()).hexdigest()[:16],
            'name': name, 'version': version, 'license': item.get('license', 'See included license'),
            'source': f'https://www.npmjs.com/package/{name}/v/{version}', 'scope': 'renderer',
            'sourceArchive': item.get('resolved', ''), 'sourceIntegrity': item.get('integrity', ''),
            'notices': [document('Upstream license and copyright notices', body)],
        })
    material = ROOT / 'CX RAI/Assets/MaterialSymbols'
    sources = json.loads((material / 'sources.json').read_text(encoding='utf-8-sig'))
    commit = sources[0]['url'].split('/')[5]
    records.append({
        'id': 'material-symbols', 'name': 'Google Material Symbols', 'version': commit,
        'license': 'Apache-2.0', 'source': f'https://github.com/google/material-design-icons/tree/{commit}', 'scope': 'icons',
        'notices': [document('LICENSE', (material / 'LICENSE').read_bytes()), document('Copyright and asset sources', 'Copyright Google LLC. Material Design icons and symbols.\n\n' + json.dumps(sources, ensure_ascii=False, indent=2))],
    })


def add_installer() -> None:
    cache = Path(os.environ.get('NUGET_PACKAGES', Path.home() / '.nuget/packages'))
    for package, display in [('microsoft.netcore.app.runtime.win-x86', '.NET Runtime for CX RAI Installer'), ('microsoft.windowsdesktop.app.runtime.win-x86', '.NET Windows Desktop Runtime for CX RAI Installer')]:
        version = '8.0.28'
        directory = cache / package / version
        notices = [document(file.name, file.read_bytes()) for file in sorted(directory.iterdir())
                   if file.is_file() and re.match(r'^(LICENSE|THIRD.PARTY.NOTICES)(\.|$)', file.name, re.I)]
        if not notices:
            raise ValueError(f'Runtime license missing: {package}')
        records.append({'id': package, 'name': display, 'version': version, 'license': 'MIT; Microsoft .NET Library License for specified Windows binaries', 'source': 'https://github.com/dotnet/core/blob/main/license-information-windows.md', 'scope': 'installer', 'notices': notices})
    parser = ArticleText()
    raw = download('https://dotnet.microsoft.com/dotnet_library_license.htm')
    try:
        html = raw.decode('utf-8')
    except UnicodeDecodeError:
        html = raw.decode('windows-1252')
    parser.feed(html)
    content = re.sub(r'\n[ \t]*\n+', '\n\n', ''.join(parser.parts)).strip()
    if 'MICROSOFT' not in content.upper() or len(content) < 3000:
        raise ValueError('Microsoft .NET Library License document could not be parsed')
    records.append({'id': 'dotnet-windows-distribution-terms', 'name': 'Microsoft .NET Library License', 'version': 'Windows distribution terms', 'license': 'Microsoft .NET Library License', 'source': 'https://dotnet.microsoft.com/dotnet_library_license.htm', 'scope': 'installer', 'notices': [document('Microsoft .NET Library License (official text)', content)]})


def main() -> None:
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--assets', type=Path)
    parser.add_argument('--check', action='store_true')
    args = parser.parse_args()
    if args.assets:
        if args.check:
            raise ValueError('--assets updates the snapshot; run --check separately')
        create_snapshot(args.assets)
    add_nuget()
    add_renderer()
    add_installer()
    agent_notice = (ROOT / 'CX RAI/Assets/Skills/THIRD-PARTY-NOTICES.txt').read_text(encoding='utf-8-sig')
    for name, source, version in [
        ('OpenCode core edit adaptation', 'https://github.com/anomalyco/opencode', 'fe046564650854594c4c5aa22270f46d9de6cace'),
        ('Humanizer skill', 'https://github.com/blader/humanizer', '0ef9fe5bc3572734fd3ae6c448fe00a30cd5dcf0'),
        ('Ponytail skills', 'https://github.com/DietrichGebert/ponytail', '96608e078b2d5ea607c5c3b8b5a54d1c1fba6846')
    ]:
        records.append({'id': 'agent-' + version, 'name': name, 'version': version, 'license': 'MIT',
                        'source': source, 'scope': 'agent', 'notices': [document('Agent third-party notices', agent_notice)]})
    office_path = ROOT / 'CX RAI/Assets/OfficeSkills/sources.json'
    office = json.loads(office_path.read_text(encoding='utf-8'))
    for bundle in office['archives']:
        with zipfile.ZipFile(office_path.parent / bundle['archive']) as archive:
            notices = [document(name, archive.read(name)) for name in archive.namelist()
                       if Path(name).name.upper() in {'LICENSE', 'NOTICES', 'LGPL-3.0.TXT', 'COPYING'}]
        for component in bundle['components']:
            records.append({'id': 'office-' + component['commit'], 'name': component['name'], 'version': component['commit'],
                            'license': 'MIT; see bundled notices for dependencies and assets', 'source': component['source'],
                            'scope': 'office-skills', 'notices': notices})
    records.sort(key=lambda item: (item['scope'], item['name'].lower(), item['version']))
    manifest = {'schemaVersion': 1, 'product': 'CX RAI', 'scopeNote': 'Restored NuGet SDK/runtime closure (including reference, build and platform packages), bundled Mermaid runtime dependency closure, Material Symbols, and the self-contained .NET installer runtime. Helper/Admin use Windows/.NET Framework system components. Historic unverified File icon PNGs are excluded from this release; Windows MDL2 glyphs replace them.', 'inputs': {relative: hashlib.sha256((ROOT / relative).read_bytes().replace(b'\r\n', b'\n')).hexdigest() for relative in ['Tools/ThirdParty/native-package-snapshot.json', 'Tools/ThirdParty/legal-source-lock.json', 'Tools/MermaidRenderer/package-lock.json', 'CX RAI/Assets/MaterialSymbols/sources.json', 'CX RAI/Assets/Skills/THIRD-PARTY-NOTICES.txt']}, 'components': records}
    outputs = {**documents, 'manifest.json': (json.dumps(manifest, ensure_ascii=False, indent=2) + '\n').encode()}
    for relative, data in outputs.items():
        file = OUTPUT / relative
        if args.check:
            if not file.is_file() or file.read_bytes() != data:
                raise ValueError(f'Generated license differs: {relative}')
        else:
            file.parent.mkdir(parents=True, exist_ok=True)
            file.write_bytes(data)
    print(f'{"Verified" if args.check else "Generated"} {len(records)} component records and {len(documents)} complete notice files.')


if __name__ == '__main__':
    main()
