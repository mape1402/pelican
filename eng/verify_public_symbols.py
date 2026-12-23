"""Verify published stable primary packages and matching public portable PDBs; never publish."""
import json
import os
from pathlib import Path
import re
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[1]


def public_context(environment):
    """Reject unqualified selection before launching any network-capable process."""
    version = environment.get('PUBLIC_VERSION', '')
    if environment.get('PUBLIC_FEED_ONLY') != 'true' or not re.fullmatch(r'(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)\.(?:0|[1-9][0-9]*)', version):
        raise ValueError('An exact stable version and explicit public-only context are required.')
    output = environment.get('DELIVERY_OUTPUT', '')
    if not output or (Path(output) / 'public-symbols.json').exists():
        raise ValueError('A fresh symbol evidence output is required.')
    return version, Path(output).resolve()


def public_environment(environment):
    """Keep the child free of publisher, GitHub, A2A and NuGet source credentials."""
    result = dict(environment)
    for name in list(result):
        upper = name.upper()
        if upper in ('GH_TOKEN', 'GITHUB_TOKEN', 'NUGET_API_KEY', 'VSS_NUGET_EXTERNAL_FEED_ENDPOINTS', 'ARTIFACTS_CREDENTIALPROVIDER_FEED_ENDPOINTS', 'NUGET_PLUGIN_PATHS', 'NUGET_CREDENTIALPROVIDERS_PATH') or upper.endswith('_A2A_TOKEN') or upper.startswith('NUGETPACKAGESOURCECREDENTIALS_'):
            result.pop(name)
    return result


def main():
    version, output = public_context(os.environ)
    output.mkdir(parents=True, exist_ok=True)
    environment = public_environment(os.environ)
    environment['DELIVERY_OUTPUT'] = str(output)
    project = ROOT / 'eng/SymbolVerification/SymbolVerification.csproj'
    # Use an isolated public restore configuration and outputs; do not mutate the evaluated source's assets.
    with tempfile.TemporaryDirectory(prefix='pelican-public-symbols-') as temporary:
        temporary = Path(temporary)
        config = temporary / 'NuGet.Config'
        config.write_text('<configuration><packageSources><clear/><add key="public" value="https://api.nuget.org/v3/index.json"/></packageSources></configuration>\n')
        environment['NUGET_PACKAGES'] = str(temporary / 'packages')
        properties = [f'-p:ArtifactsPath={temporary / "artifacts"}', '-p:UseArtifactsOutput=true', '-p:MinVerSkip=true', f'-p:Version={version}', f'-p:PackageVersion={version}']
        try:
            subprocess.run(['dotnet', 'restore', str(project), '--configfile', str(config), '-p:NuGetAudit=true', '-p:NuGetAuditMode=all', '-p:TreatWarningsAsErrors=true', *properties], cwd=ROOT, env=environment, check=True)
            subprocess.run(['dotnet', 'build', str(project), '-c', 'Release', '--no-restore', '-m:1', '-nr:false', '-p:TreatWarningsAsErrors=true', *properties], cwd=ROOT, env=environment, check=True)
            subprocess.run(['dotnet', str(temporary / 'artifacts/bin/SymbolVerification/release/SymbolVerification.dll')], cwd=ROOT, env=environment, check=True)
        except subprocess.CalledProcessError:
            receipt = output / 'public-symbols.json'
            if not receipt.exists():
                receipt.write_text(json.dumps({'status': 'failed', 'version': version, 'error': 'Public symbol verifier restore or build failed.'}) + '\n')
            raise


if __name__ == '__main__':
    main()
