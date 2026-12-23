"""Read-only Pelican qualification. This script never publishes or grants release authority."""
import argparse
import hashlib
from decimal import Decimal
import json
import os
from pathlib import Path
import re
import shutil
import subprocess
import tempfile
import xml.etree.ElementTree as ET

ROOT = Path(__file__).resolve().parents[1]
FRAMEWORKS = ('net8.0', 'net9.0', 'net10.0')
COVERAGE_POLICY = json.loads((ROOT / 'eng/package-inventory.json').read_text())['coverage']
MINIMUMS = {'lines': Decimal(str(COVERAGE_POLICY['lineMinimum'])),
            'branches': Decimal(str(COVERAGE_POLICY['branchMinimum']))}


def version_arguments(explicit=None, environment=None):
    """Apply one consistent verification version without editing stable source metadata."""
    environment = os.environ if environment is None else environment
    values = {value for value in [explicit, *(environment.get(name) for name in
              ('INTERNAL_VERSION', 'PUBLIC_VERSION', 'PACKAGE_VERSION'))] if value}
    if len(values) > 1:
        raise ValueError('Conflicting verification versions.')
    if not values:
        return []
    version = values.pop()
    if not re.fullmatch(r'(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)(?:-[0-9A-Za-z]+(?:[.-][0-9A-Za-z]+)*)?', version):
        raise ValueError('Invalid verification version.')
    return [f'-p:Version={version}', f'-p:PackageVersion={version}',
            f'-p:MinVerVersion={version}', f'-p:MinVerVersionOverride={version}',
            '-p:MinVerSkip=true', '-p:ContinuousIntegrationBuild=true']


def coverage_counts(path):
    """Fail closed on missing, malformed, empty or below-floor Cobertura evidence."""
    root = ET.parse(path).getroot()
    if root.tag != 'coverage':
        raise ValueError('Cobertura coverage root is required.')
    result = {}
    for kind in ('lines', 'branches'):
        covered = int(root.attrib[kind + '-covered'])
        total = int(root.attrib[kind + '-valid'])
        if total <= 0 or covered < 0 or covered > total:
            raise ValueError('Complete nonempty coverage counts are required.')
        percent = Decimal(covered) * 100 / Decimal(total)
        result[kind] = {'covered': covered, 'total': total, 'percent': str(percent)}
        if percent < MINIMUMS[kind]:
            raise ValueError(f'{kind} coverage {percent}% is below the proposed floor {MINIMUMS[kind]}%.')
    return result


def run(command, extra_environment=None):
    """Run fixed argv without passing publishing or agent credentials to source commands."""
    environment = dict(os.environ)
    for name in list(environment):
        if name in ('GH_TOKEN', 'GITHUB_TOKEN', 'NUGET_API_KEY') or name.endswith('_A2A_TOKEN'):
            environment.pop(name)
    environment.update(extra_environment or {})
    print('+ ' + ' '.join(command), flush=True)
    subprocess.run(command, cwd=ROOT, env=environment, check=True)


def select_coverage_report(paths):
    """Deduplicate identical collector/attachment copies; reject missing or conflicting datasets."""
    unique = {}
    for path in paths:
        unique.setdefault(hashlib.sha256(path.read_bytes()).hexdigest(), path)
    if len(unique) != 1:
        raise ValueError('Exactly one fresh unique consolidated Cobertura report is required.')
    return next(iter(unique.values()))


def coverage_tool():
    """Use the centrally pinned, restored and audited reporting tool, never a floating global install."""
    assets = json.loads((ROOT / 'tests/Pelican.Mediator.Tests/obj/project.assets.json').read_text())
    identity = 'ReportGenerator/' + COVERAGE_POLICY['reportGeneratorVersion']
    package = assets['libraries'][identity]
    if package['type'] != 'package':
        raise ValueError('Pinned reporting package is required.')
    tools = [Path(folder) / package['path'] / 'tools/net8.0/ReportGenerator.dll'
             for folder in assets['packageFolders']]
    available = [tool for tool in tools if tool.is_file()]
    if len(available) != 1:
        raise ValueError('Exactly one pinned restored reporting tool is required.')
    return available[0]


def validate_coverage_scope(path):
    """Require exactly both evaluated library assemblies, excluding test/fixture coverage."""
    root = ET.parse(path).getroot()
    names = [package.attrib.get('name') for package in root.findall('./packages/package')]
    if len(names) != 2 or set(names) != {'Pelican.Mediator', 'Pelican.Testing'}:
        raise ValueError('Consolidated coverage must include exactly both reviewed library assemblies.')


def test(version):
    """Execute all suites on every supported runtime and merge library-only net8 coverage."""
    report = ROOT / 'artifacts/coverage/coverage.cobertura.xml'
    raw = ROOT / 'artifacts/coverage/raw'
    if report.exists() or (raw.exists() and any(raw.iterdir())):
        raise ValueError('Fresh coverage evidence is required; retain earlier evidence outside the checkout.')
    projects = tuple(Path(path).stem for path in json.loads((ROOT / 'eng/package-inventory.json').read_text())['testProjects'])
    for framework in FRAMEWORKS:
        for project in projects:
            results = raw / project if framework == 'net8.0' else ROOT / 'artifacts/test-results'
            command = ['dotnet', 'test', f'tests/{project}/{project}.csproj', '-c', 'Release',
                       '--no-build', '--no-restore', '--framework', framework,
                       '--logger', f'trx;LogFileName={project}-{framework}.trx',
                       '--results-directory', str(results), '-m:1', '-nr:false', *version]
            if framework == 'net8.0':
                command += ['--collect:XPlat Code Coverage']
            with tempfile.TemporaryDirectory(prefix='pelican-vstest-') as temporary:
                run(command, {'VSTEST_ARTIFACTS_DIRECTORY': temporary})
    inputs = [select_coverage_report(sorted((raw / project).glob('**/coverage.cobertura.xml')))
              for project in projects]
    merged = ROOT / 'artifacts/coverage/merged'
    run(['dotnet', str(coverage_tool()), '-reports:' + ';'.join(str(path) for path in inputs),
         '-targetdir:' + str(merged), '-reporttypes:Cobertura;JsonSummary',
         '-assemblyfilters:+Pelican.Mediator;+Pelican.Testing'])
    validate_coverage_scope(merged / 'Cobertura.xml')
    shutil.copyfile(merged / 'Cobertura.xml', report)
    measured = coverage_counts(report)
    (report.parent / 'summary.json').write_text(json.dumps(measured, indent=2) + '\n')
    print(json.dumps({'coverage': measured, 'lineMinimum': str(MINIMUMS['lines']), 'branchMinimum': str(MINIMUMS['branches']),
                      'agreementPending': COVERAGE_POLICY['agreementPending']}), flush=True)


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('stage', choices=['restore', 'build', 'test', 'analyzers'])
    parser.add_argument('--version', help='Verification-only override; never a publication authorization.')
    args = parser.parse_args()
    version = version_arguments(args.version)
    if args.stage == 'restore':
        run(['dotnet', 'restore', 'Pelican.sln', '-p:NuGetAudit=true', '-p:NuGetAuditMode=all',
             '-p:NuGetAuditLevel=low', '-p:TreatWarningsAsErrors=true', *version])
    elif args.stage == 'build':
        run(['dotnet', 'build', 'Pelican.sln', '-c', 'Release', '--no-restore', '-m:1', '-nr:false', *version])
    elif args.stage == 'analyzers':
        run(['dotnet', 'build', 'Pelican.sln', '-c', 'Release', '--no-restore', '-m:1', '-nr:false',
             '-p:RunAnalyzers=true', '-p:RunAnalyzersDuringBuild=true', '-p:TreatWarningsAsErrors=true', *version])
    else:
        test(version)


if __name__ == '__main__':
    main()
