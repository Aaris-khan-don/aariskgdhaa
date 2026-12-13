#!/usr/bin/env python3
"""Exercise the actual bounded rival foot-probe queue, dispatch and eligibility.

Physics test doubles make 15/30/60 Hz service ordering deterministic. The
native Play Mode crowd fixture separately checks real CharacterControllers
and support rays; neither test certifies a physical phone's frame time.
Generated sources, compiler outputs and caches are confined to /tmp.
"""
import argparse
import os
from pathlib import Path
import shutil
import subprocess
import tempfile

ROOT = Path(__file__).resolve().parents[2]


def source_block(source, marker):
    start = source.index(marker)
    opening = source.index('{', start)
    depth = 1
    for end in range(opening + 1, len(source)):
        depth += (source[end] == '{') - (source[end] == '}')
        if depth == 0:
            return source[start:end + 1]
    raise AssertionError('Unterminated production block: ' + marker)


def fixture_source():
    source = (ROOT / 'Assets/AarisWorld/Scripts/AarisOfflineRival.Presentation.cs').read_text()
    fixture = (ROOT / 'Tools/Validation/RivalFootProbeTests.cs').read_text()
    for placeholder, signature in (
        ('PRODUCTION_QUEUE', 'internal sealed class AarisRivalFootProbeQueue'),
        ('PRODUCTION_REQUEST', 'internal void RequestRivalFootProbe('),
        ('PRODUCTION_REFRESH', 'internal bool TryRefreshRivalFootSupport('),
    ):
        marker = '/* ' + placeholder + ' */'
        assert fixture.count(marker) == 1
        fixture = fixture.replace(marker, source_block(source, signature))
    return fixture


def main():
    parser = argparse.ArgumentParser(description=__doc__)
    parser.add_argument('--emit', type=Path, help='Write the generated fixture to a path under /tmp')
    parser.add_argument('--dotnet', type=Path, help='Use this .NET 8 SDK instead of Mono')
    args = parser.parse_args()
    fixture = fixture_source()
    if args.emit:
        output = args.emit.resolve()
        if not output.is_relative_to('/tmp'):
            raise SystemExit('Generated fixture must be under /tmp')
        output.parent.mkdir(parents=True, exist_ok=True)
        output.write_text(fixture)
        return
    with tempfile.TemporaryDirectory(prefix='aaris-rival-foot-probe-', dir='/tmp') as directory:
        path = Path(directory)
        generated = path / 'RivalFootProbeTests.cs'
        generated.write_text(fixture)
        if args.dotnet:
            project = path / 'RivalFootProbeTests.csproj'
            project.write_text('''<Project Sdk="Microsoft.NET.Sdk"><PropertyGroup>
<OutputType>Exe</OutputType><TargetFramework>net8.0</TargetFramework>
<EnableDefaultCompileItems>false</EnableDefaultCompileItems><Optimize>true</Optimize>
</PropertyGroup><ItemGroup><Compile Include="RivalFootProbeTests.cs" /></ItemGroup></Project>''')
            (path / 'NuGet.Config').write_text(
                '<configuration><packageSources><clear /></packageSources></configuration>')
            env = dict(os.environ, DOTNET_CLI_TELEMETRY_OPTOUT='1', DOTNET_NOLOGO='1',
                       DOTNET_CLI_HOME=str(path / 'cli'), NUGET_PACKAGES=str(path / 'packages'))
            subprocess.run([str(args.dotnet.resolve()), 'build', str(project), '-c', 'Release', '--nologo'],
                           check=True, cwd=path, env=env, timeout=60)
            subprocess.run([str(args.dotnet.resolve()), str(path / 'bin/Release/net8.0/RivalFootProbeTests.dll')],
                           check=True, cwd=path, env=env, timeout=60)
        else:
            editor_data = os.environ.get('AARIS_UNITY_EDITOR_DATA')
            if editor_data:
                editor = Path(editor_data)
                mono = editor / 'MonoBleedingEdge/bin/mono'
                compiler = [str(mono), str(editor / 'MonoBleedingEdge/lib/mono/4.5/csc.exe')]
            else:
                mono, mcs = shutil.which('mono'), shutil.which('mcs')
                if not mono or not mcs:
                    raise SystemExit('Install mono-mcs, set AARIS_UNITY_EDITOR_DATA or pass --dotnet PATH')
                compiler = [mcs]
            executable = path / 'regressions.exe'
            subprocess.run(compiler + ['-nologo', '-langversion:latest', '-optimize+',
                                      '-out:' + str(executable), str(generated)],
                           check=True, timeout=60)
            subprocess.run([str(mono), str(executable)], check=True, timeout=60)


if __name__ == '__main__':
    main()
