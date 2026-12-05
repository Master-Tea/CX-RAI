"""Rebuild the pinned Office skill archives from reviewed upstream checkouts."""
import argparse
import hashlib
import json
from pathlib import Path
import subprocess
import zipfile

ROOT = Path(__file__).resolve().parents[1]
PINS = {
    'ppt-master': ('https://github.com/hugohe3/ppt-master', '4a68cddaf40dc87891e6b64c6a69ef46adc1110c'),
    'docx-cli': ('https://github.com/kklimuk/docx-cli', '22e3e2f2b4d09a5b1641ffea66b47c4cdf13190e'),
    'hermes-office': ('https://github.com/NousResearch/hermes-agent', '71736c9f32597bbca9d89cede5aa136e55946b2f'),
    'bread': ('https://github.com/Bread-Technologies/Bread_Excel_Agent', '3766fe9e270c38ac34a10dd869b731a6f0d51d0e'),
}


def tree(folder, prefix=''):
    return {prefix + p.relative_to(folder).as_posix(): p for p in sorted(folder.rglob('*'))
            if p.is_file() and not any(part in {'.git', '__pycache__'} for part in p.parts)
            and p.name not in {'.env', '.DS_Store'}}


def bundle(name, files, components):
    output = ROOT / 'CX RAI/Assets/OfficeSkills'
    output.mkdir(exist_ok=True)
    target = output / (name + '.zip')
    with zipfile.ZipFile(target, 'w', compression=zipfile.ZIP_DEFLATED, compresslevel=9) as archive:
        for relative, source in sorted(files.items()):
            assert not relative.startswith('/') and '..' not in Path(relative).parts
            entry = zipfile.ZipInfo(relative, date_time=(2026, 1, 1, 0, 0, 0))
            entry.compress_type = zipfile.ZIP_DEFLATED
            archive.writestr(entry, source.read_bytes())
    with zipfile.ZipFile(target) as archive:
        assert archive.testzip() is None
    result = {'name': name, 'archive': target.name, 'sha256': hashlib.sha256(target.read_bytes()).hexdigest(),
              'fileCount': len(files), 'components': [dict(name=c, source=PINS[c][0], commit=PINS[c][1], license='MIT') for c in components]}
    print(f'{name}: {len(files)} files, {target.stat().st_size} bytes')
    return result


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--sources', type=Path, required=True)
    sources = parser.parse_args().sources.resolve()
    for name, (_, pin) in PINS.items():
        directory = sources / name
        if (directory / '.git').exists():
            actual = subprocess.check_output(['git', '-C', str(directory), 'rev-parse', 'HEAD'], text=True).strip()
        else:
            actual = (directory / 'COMMIT').read_text().strip()
        if actual != pin:
            raise ValueError(f'Unexpected upstream version: {name}: {actual}')

    presentations = tree(sources / 'ppt-master/skills/ppt-master')
    assert all(p in presentations for p in ['SKILL.md', 'LICENSE', 'SPONSORS.md', 'SPONSORS_CN.md', 'scripts/attribution_guard.py', 'workflows/routing.md'])
    documents = tree(sources / 'docx-cli/skills/docx-cli')
    for name in ['LICENSE', 'NOTICES', 'LGPL-3.0.txt']:
        documents[name] = sources / 'docx-cli' / name
    documents['bootstrap.ps1'] = ROOT / 'Tools/OfficeSkills/docx-bootstrap.ps1'
    spreadsheets = tree(sources / 'hermes-office', 'hermes/')
    spreadsheets.update(tree(sources / 'bread/excel_action_space/tools', 'bread/excel_action_space/tools/'))
    for name in ['README.md', 'LICENSE', 'requirements.txt']:
        spreadsheets['bread/' + name] = sources / 'bread' / name
    assert 'hermes/SKILL.md' in spreadsheets and 'hermes/LICENSE' in spreadsheets
    inventory = {'schemaVersion': 1, 'archives': [
        bundle('presentations', presentations, ['ppt-master']),
        bundle('documents', documents, ['docx-cli']),
        bundle('spreadsheets', spreadsheets, ['hermes-office', 'bread'])],
        'docxRuntime': {'version': '0.28.0', 'platform': 'windows-x64',
                        'source': 'https://github.com/kklimuk/docx-cli/releases/download/v0.28.0/docx-windows-x64.exe',
                        'sha256': '48a652079f6838ff3dc3fc613481e8a545fd9f0acd4d620f2cc03a80872378d3'}}
    (ROOT / 'CX RAI/Assets/OfficeSkills/sources.json').write_text(json.dumps(inventory, indent=2) + '\n', encoding='utf-8')


if __name__ == '__main__':
    main()
