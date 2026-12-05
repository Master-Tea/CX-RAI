#!/usr/bin/env python3
"""Offline release gate for bundled CX RAI inventory and license documents."""
import hashlib
import json
from pathlib import Path
import re
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
NOTICE_ROOT = ROOT / 'CX RAI/Assets/ThirdParty'
manifest = json.loads((NOTICE_ROOT / 'manifest.json').read_text(encoding='utf-8'))
assert manifest['schemaVersion'] == 1
for relative, checksum in manifest['inputs'].items():
    assert not Path(relative).is_absolute() and '..' not in Path(relative).parts
    assert hashlib.sha256((ROOT / relative).read_bytes().replace(b'\r\n', b'\n')).hexdigest() == checksum, f'Stale inventory: {relative}'
identities = set()
document_count = set()
for component in manifest['components']:
    assert component['id'] not in identities
    identities.add(component['id'])
    assert component['name'] and component['version'] and component['license']
    assert component['source'].startswith('https://')
    assert component['notices']
    complete = False
    for notice in component['notices']:
        assert re.fullmatch(r'texts/[a-f0-9]{64}\.txt', notice['path'])
        data = (NOTICE_ROOT / notice['path']).read_bytes()
        assert hashlib.sha256(data).hexdigest() == notice['sha256']
        assert Path(notice['path']).stem == notice['sha256']
        data.decode('utf-8-sig')
        complete |= len(data) > 150
        document_count.add(notice['path'])
    assert complete, f'Incomplete legal text: {component["name"]}'
snapshot = json.loads((ROOT / 'Tools/ThirdParty/native-package-snapshot.json').read_text())
nuget = {component['name'] + '/' + component['version']: component for component in manifest['components'] if component['scope'] == 'nuget'}
assert len(nuget) == len(snapshot['packages'])
for package in snapshot['packages']:
    component = nuget[package['name'] + '/' + package['version']]
    assert package['sha512'] == component['packageSha512']
renderer = json.loads((ROOT / 'Tools/MermaidRenderer/package-lock.json').read_text())
runtime = {location: item for location, item in renderer['packages'].items() if location and not item.get('dev')}
bundled = [component for component in manifest['components'] if component['scope'] == 'renderer']
assert len(runtime) == len(bundled)
for component in bundled:
    assert runtime['node_modules/' + component['name']]['version'] == component['version']
    assert component['sourceArchive'].startswith('https://registry.npmjs.org/')
project = ET.parse(ROOT / 'CX RAI/CX RAI.csproj')
content = [node.attrib['Include'] for node in project.iter() if node.tag.endswith('}Content') and 'Include' in node.attrib]
assert 'Assets\\ThirdParty\\manifest.json' in content
assert 'Assets\\ThirdParty\\texts\\*.txt' in content
assert not any('File icon' in item for item in content), 'Unverified historical PNGs must not ship'
xaml = ET.parse(ROOT / 'CX RAI/Views/SettingsAboutPage.xaml')
panel = next(node for node in xaml.iter() if node.attrib.get('{http://schemas.microsoft.com/winfx/2006/xaml}Name') == 'ThirdPartyPanel')
assert panel.attrib['Visibility'] == 'Collapsed'
print(f'CX RAI third-party notices passed: {len(manifest["components"])} components, {len(document_count)} complete legal documents, SDK/renderer closure and default collapse verified.')
