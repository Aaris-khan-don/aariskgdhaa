#!/usr/bin/env python3
"""Execute the real Termux installer offline across an existing repository setup."""
import fcntl
import hashlib
import json
import os
from pathlib import Path
import re
import subprocess
import sys
import tempfile
import unittest


ROOT = Path(__file__).resolve().parents[2]
INSTALLER = ROOT / 'Tools/Codespaces/install_termux_commands.sh'
REPOSITORY = 'sundamunda299-rok/Unity-Game-Aris'
SHA = 'a' * 40
SOURCE_LINE = 'source "$HOME/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces/termux_functions.sh"'


class InstallerMigrationTests(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='aaris-installer-migration-', dir='/tmp')
        self.root = Path(self.temporary.name)
        self.home = self.root / 'home'
        self.bin = self.root / 'bin'
        self.tmp = self.root / 'tmp'
        for directory in (self.home, self.bin, self.tmp):
            directory.mkdir()
        self.log = self.root / 'commands.jsonl'
        self.runtime = self.home / '.local/share/aaris-termux/repos/1476186335'
        old_release = self.home / '.local/share/aaris-termux/releases' / ('f' * 40)
        self.old_files = {
            old_release / 'Tools/Codespaces/termux_functions.sh':
                b'export OLD_SOURCE_READ=1\nCF() { echo OLD_FUNCTION_INVOKED; }\n'
                b'CD() { echo OLD_FUNCTION_INVOKED; }\n',
            self.home / '.config/aaris-ai/control.json':
                b'{"canonical":"sundamunda289-art/Unity-Game-Aris","operation":"old-operation"}\n',
            self.home / '.config/aaris-ai/master-gh/hosts.yml': b'PRIVATE_OLD_MASTER_CREDENTIAL\n',
            self.home / '.config/aaris-ai/codespace-gh/hosts.yml': b'PRIVATE_OLD_HOST_CREDENTIAL\n',
            self.home / '.local/share/aaris-cf-runner/current-profile.json':
                b'{"operation_id":"old-cloudflare-operation"}\n',
            self.home / '.local/share/aaris-cf-runner/operations/old/profile/credential':
                b'PRIVATE_OLD_CLOUDFLARE_CREDENTIAL\n',
        }
        for path, content in self.old_files.items():
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(content)
        self.old_current = self.home / '.local/share/aaris-termux/current'
        self.old_current.symlink_to(old_release)
        self.old_target = os.readlink(self.old_current)
        self.old_rc = (
            '# Existing owner shell settings\nexport OWNER_SETTING=preserved\n'
            'source "$HOME/.local/share/aaris-termux/current/Tools/Codespaces/termux_functions.sh"\n'
            + ''.join("alias " + command + "='echo OLD_ALIAS_INVOKED'\n"
                      for command in ('CCF', 'CF', 'cf', 'MAIN', 'CD', 'cd', 'GA'))
        )
        (self.home / '.bashrc').write_text(self.old_rc)
        self.environment = {key: value for key, value in os.environ.items()
                            if not key.startswith(('AARIS_', 'GH_', 'GITHUB_', 'BASH_FUNC_'))
                            and key not in ('BASH_ENV', 'ENV', 'CDPATH')}
        self.environment.update({
            'HOME': str(self.home), 'TMPDIR': str(self.tmp), 'PREFIX': str(self.root / 'prefix'),
            'PATH': str(self.bin) + os.pathsep + os.environ.get('PATH', '/usr/bin:/bin'),
            'HISTFILE': '/dev/null', 'TEST_SOURCE_ROOT': str(ROOT),
            'TEST_COMMAND_LOG': str(self.log), 'TEST_SOURCE_SHA': SHA,
        })
        self.write_tool('pkg', """
import json, os, sys
with open(os.environ['TEST_COMMAND_LOG'], 'a') as output:
    output.write(json.dumps({'tool':'pkg', 'args':sys.argv[1:]})+'\\n')
""")
        self.write_tool('proot-distro', "raise SystemExit('Unexpected guest command')\n")
        self.write_tool('gh', """
raise SystemExit('Unexpected GitHub account operation in installation/status test')
""")
        self.write_tool('curl', """
import json, os, pathlib, re, sys
args=sys.argv[1:]
repo='sundamunda299-rok/Unity-Game-Aris'
def fetch(url, target):
    with open(os.environ['TEST_COMMAND_LOG'], 'a') as output:
        output.write(json.dumps({'tool':'curl', 'url':url, 'retry_transport':'--retry-all-errors' in args,
            'http1':'--http1.1' in args})+'\\n')
    if url=='https://raw.githubusercontent.com/'+repo+'/main/Tools/Codespaces/termux_release.json':
        manifest=os.environ.get('TEST_RELEASE_MANIFEST')
        if not manifest:
            raise SystemExit(56)
        target.write_text(manifest)
    elif url=='https://api.github.com/repos/'+repo:
        target.write_text(json.dumps({'id':int(os.environ.get('TEST_REPOSITORY_ID','1476186335')),
            'owner':{'id':362433507}, 'full_name':repo}))
    elif url=='https://api.github.com/repos/'+repo+'/git/ref/heads/main':
        target.write_text(json.dumps({'object':{'sha':os.environ['TEST_SOURCE_SHA']}}))
    elif url in ('https://raw.githubusercontent.com/'+repo+'/main/Tools/Codespaces/install_termux_commands.sh',
                 'https://api.github.com/repos/'+repo+'/contents/Tools/Codespaces/install_termux_commands.sh?ref=main'):
        mode=os.environ.get('TEST_FAIL_BOOTSTRAP')
        if mode=='both' or (mode=='raw' and url.startswith('https://raw.')):
            target.write_bytes(b'#!/bin/bash\\n')
            raise SystemExit(56)
        target.write_bytes((pathlib.Path(os.environ['TEST_SOURCE_ROOT'])/'Tools/Codespaces/install_termux_commands.sh').read_bytes())
    else:
        prefix='https://raw.githubusercontent.com/'+repo+'/'+os.environ['TEST_SOURCE_SHA']+'/'
        api='https://api.github.com/repos/'+repo+'/contents/'
        if url.startswith(prefix):
            relative=url[len(prefix):]
        elif url.startswith(api) and url.endswith('?ref='+os.environ['TEST_SOURCE_SHA']):
            assert 'Accept: application/vnd.github.raw+json' in args
            relative=url[len(api):].split('?')[0]
        else:
            raise SystemExit('Unexpected canonical download destination')
        if not re.fullmatch(r'Tools/(Codespaces|Turbo)/[A-Za-z0-9_]+\\.(py|sh)',relative):
            raise SystemExit('Unexpected runtime path')
        if (relative==os.environ.get('TEST_FAIL_DOWNLOAD')
                or (url.startswith(prefix) and relative==os.environ.get('TEST_FAIL_RAW'))):
            target.write_bytes(b'partial transfer\\n')
            raise SystemExit(56)
        target.write_bytes((pathlib.Path(os.environ['TEST_SOURCE_ROOT'])/relative).read_bytes())
for i, arg in enumerate(args):
    if arg.startswith('https://'):
        assert args[i+1] == '-o'
        fetch(arg, pathlib.Path(args[i+2]))
""")

    def tearDown(self):
        self.temporary.cleanup()

    def write_tool(self, name, source):
        path = self.bin / name
        path.write_text('#!' + sys.executable + '\n' + source)
        path.chmod(0o700)

    def install(self, **environment):
        return subprocess.run(['bash', str(INSTALLER)], env={**self.environment, **environment},
                              text=True, capture_output=True, timeout=30)

    def assert_old_state_preserved(self):
        for path, content in self.old_files.items():
            self.assertEqual(path.read_bytes(), content, str(path))
        self.assertEqual(os.readlink(self.old_current), self.old_target)

    def commands(self):
        return [json.loads(line) for line in self.log.read_text().splitlines()] if self.log.exists() else []

    def test_real_install_preserves_old_profiles_and_replaces_only_selected_shortcuts(self):
        result = self.install()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assert_old_state_preserved()
        self.assertTrue((self.home / '.bashrc').read_text().startswith(self.old_rc))
        self.assertEqual((self.home / '.bashrc').read_text().splitlines().count(SOURCE_LINE), 1)
        backups = list((self.home / '.config/aaris-ai/repos/1476186335/install-backups').iterdir())
        self.assertEqual(len(backups), 1)
        self.assertEqual(backups[0].read_text(), self.old_rc)
        release = self.runtime / 'releases' / SHA
        self.assertEqual((self.runtime / 'current').resolve(), release)
        self.assertEqual((release / 'SOURCE_SHA').read_text().strip(), SHA)
        script = '''
source "$HOME/.bashrc"
[[ "$OWNER_SETTING" == preserved && "$OLD_SOURCE_READ" == 1 ]] || exit 81
[[ "$(type -t GA)" == function ]] || exit 84
[[ "$(GA status 2>&1)" == GA_RUN_CD_FIRST ]] || exit 85
[[ "$(type -t GH)" == function && "$(type -t gh)" != function ]] || exit 86
[[ "$(GH status 2>&1)" == GA_RUN_CD_FIRST ]] || exit 87
GH() { echo existing; }
source "$HOME/.local/share/aaris-termux/repos/1476186335/current/Tools/Codespaces/termux_functions.sh"
[[ "$(GH)" == existing ]] || exit 88
CCF --status
CF --status
cf --status
MAIN --status
CD --status
cd --status
cd "$TMPDIR"
[[ "$PWD" == "$TMPDIR" ]] || exit 82
builtin cd
[[ "$PWD" == "$HOME" ]] || exit 83
'''
        launched = subprocess.run(['bash', '--noprofile', '--norc', '-ic', script],
                                  env=self.environment, text=True, capture_output=True, timeout=30)
        self.assertEqual(launched.returncode, 0, launched.stdout + launched.stderr)
        self.assertEqual(launched.stdout.count('"canonical": "' + REPOSITORY + '"'), 6)
        self.assertNotIn('OLD_ALIAS_INVOKED', launched.stdout)
        self.assertNotIn('OLD_FUNCTION_INVOKED', launched.stdout)
        self.assertNotIn('PRIVATE_OLD_', result.stdout + result.stderr + launched.stdout + launched.stderr)
        self.assert_old_state_preserved()
        normal = subprocess.run(['bash', '--noprofile', '--norc', '-c',
                                 'source "$1"; [[ "$(type -t cd)" == builtin ]]',
                                 'test', str(release / 'Tools/Codespaces/termux_functions.sh')],
                                env=self.environment, text=True, capture_output=True, timeout=10)
        self.assertEqual(normal.returncode, 0, normal.stdout + normal.stderr)

    def test_reinstallation_is_idempotent_without_rewriting_immutable_release(self):
        self.assertEqual(self.install().returncode, 0)
        controller = self.runtime / 'releases' / SHA / 'Tools/Codespaces/switch_controller.py'
        before = (controller.stat().st_ino, controller.read_bytes())
        prior_commands = len(self.commands())
        repeated = self.install()
        self.assertEqual(repeated.returncode, 0, repeated.stdout + repeated.stderr)
        self.assertEqual((controller.stat().st_ino, controller.read_bytes()), before)
        self.assertTrue(all(call['url'].startswith('https://api.github.com/')
                            for call in self.commands()[prior_commands:]))
        self.assertEqual((self.home / '.bashrc').read_text().splitlines().count(SOURCE_LINE), 1)
        self.assertEqual(len(list((self.home / '.config/aaris-ai/repos/1476186335/install-backups').iterdir())), 1)
        self.assert_old_state_preserved()

    def test_wrong_numeric_repository_identity_stops_before_runtime_downloads(self):
        result = self.install(TEST_REPOSITORY_ID='1443109769')
        self.assertNotEqual(result.returncode, 0)
        self.assertFalse((self.runtime / 'current').exists())
        self.assertEqual((self.home / '.bashrc').read_text(), self.old_rc)
        self.assertFalse(any('raw.githubusercontent.com' in call.get('url', '') for call in self.commands()))
        self.assert_old_state_preserved()

    def test_download_failure_preserves_previously_selected_release(self):
        self.assertEqual(self.install().returncode, 0)
        before = os.readlink(self.runtime / 'current')
        rc = (self.home / '.bashrc').read_bytes()
        result = self.install(TEST_SOURCE_SHA='b' * 40,
                              TEST_FAIL_DOWNLOAD='Tools/Codespaces/provision_codespace.py')
        self.assertNotEqual(result.returncode, 0)
        self.assertEqual(os.readlink(self.runtime / 'current'), before)
        self.assertEqual((self.home / '.bashrc').read_bytes(), rc)
        self.assertFalse((self.runtime / 'releases' / ('b' * 40)).exists())
        partial = self.runtime / 'releases' / ('.download-' + 'b' * 40)
        already_downloaded = partial / 'Tools/Codespaces/termux_controller.sh'
        self.assertEqual(already_downloaded.read_bytes(), (ROOT / 'Tools/Codespaces/termux_controller.sh').read_bytes())
        self.assertFalse((partial / 'Tools/Codespaces/provision_codespace.py').exists())
        count = len(self.commands())
        self.assertEqual(self.install(TEST_SOURCE_SHA='b' * 40).returncode, 0)
        self.assertFalse(any('/termux_controller.sh' in call.get('url','') for call in self.commands()[count:]))
        self.assertFalse(partial.exists())
        self.assert_old_state_preserved()

    def test_existing_tools_skip_package_manager_refresh(self):
        result = self.install()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertFalse(any(call['tool'] == 'pkg' for call in self.commands()))
        self.assertTrue(all(call['http1'] and call['retry_transport'] for call in self.commands()
                            if call.get('url', '').startswith('https://raw.githubusercontent.com/')))

    def test_ssl_eof_switches_remaining_downloads_to_github_contents(self):
        result = self.install(TEST_FAIL_RAW='Tools/Codespaces/termux_functions.sh')
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        urls = [call['url'] for call in self.commands()]
        first = 'https://raw.githubusercontent.com/' + REPOSITORY + '/' + SHA + '/'
        alternate = 'https://api.github.com/repos/' + REPOSITORY + '/contents/'
        self.assertIn(first + 'Tools/Codespaces/termux_functions.sh', urls)
        self.assertIn(alternate + 'Tools/Codespaces/termux_functions.sh?ref=' + SHA, urls)
        self.assertIn(alternate + 'Tools/Codespaces/switch_controller.py?ref=' + SHA, urls)
        self.assertNotIn(first + 'Tools/Codespaces/switch_controller.py', urls)
        self.assert_old_state_preserved()

    def test_local_package_installs_with_curl_down_and_checks_all_source_bytes(self):
        bundle = self.root / 'bundle'
        bundle.mkdir()
        names = INSTALLER.read_text().split('\nFILES=(\n', 1)[1].split('\n)', 1)[0].split()
        checksums = []
        for name in names:
            data = (ROOT / name).read_bytes()
            target = bundle / name
            target.parent.mkdir(parents=True, exist_ok=True)
            target.write_bytes(data)
            checksums.append(hashlib.sha256(data).hexdigest() + '  ' + name)
        (bundle / 'SOURCE_SHA').write_text(SHA + '\n')
        (bundle / 'repository.json').write_text(json.dumps(
            {'id':1476186335, 'owner':{'id':362433507}, 'full_name':REPOSITORY}))
        (bundle / 'CHECKSUMS').write_text('\n'.join(checksums) + '\n')
        options = {'AARIS_INSTALL_BUNDLE_DIR': str(bundle), 'AARIS_INSTALL_SHA': SHA}
        result = self.install(**options)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(self.commands(), [])
        self.assertEqual((self.runtime / 'current/SOURCE_SHA').read_text().strip(), SHA)
        (bundle / names[0]).write_bytes(b'tampered package')
        self.assertEqual(self.install(**options).returncode, 4)
        self.assertEqual(self.commands(), [])
        self.assertEqual((self.runtime / 'current/SOURCE_SHA').read_text().strip(), SHA)
        self.assert_old_state_preserved()

    def test_install_from_inside_proot_stops_without_downloads(self):
        result = self.install(PD_CONTAINER='fixture')
        self.assertEqual(result.returncode, 2)
        self.assertIn('Android Termux', result.stdout)
        self.assertEqual(self.commands(), [])
        self.assert_old_state_preserved()

    def test_documented_single_paste_loads_shortcuts_and_launches_installed_controller(self):
        guide = (ROOT / 'Docs/TERMUX_ACCOUNT_SWITCH.md').read_text()
        block = guide.split('```bash\n', 1)[1].split('```', 1)[0]
        self.assertTrue(block.rstrip().endswith('/termux_controller.sh" cf'))
        commands = block.rstrip() + ' --status\n' + 'declare -F CF MAIN CD >/dev/null\n'
        result = subprocess.run(['bash', '--noprofile', '--norc', '-ic', commands],
                                env={**self.environment, 'TEST_FAIL_BOOTSTRAP': 'raw'},
                                text=True, capture_output=True, timeout=30)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('"canonical": "' + REPOSITORY + '"', result.stdout)
        self.assertNotIn('OLD_FUNCTION_INVOKED', result.stdout)
        self.assert_old_state_preserved()

    def test_failed_bootstrap_download_does_not_start_an_older_installed_controller(self):
        self.assertEqual(self.install().returncode, 0)
        prior_current = os.readlink(self.runtime / 'current')
        guide = (ROOT / 'Docs/TERMUX_ACCOUNT_SWITCH.md').read_text()
        block = guide.split('```bash\n', 1)[1].split('```', 1)[0]
        result = subprocess.run(['bash', '--noprofile', '--norc', '-ic', block.rstrip() + ' --status\n'],
                                env={**self.environment, 'TEST_FAIL_BOOTSTRAP': 'both'},
                                text=True, capture_output=True, timeout=20)
        self.assertEqual(result.returncode, 56, result.stdout + result.stderr)
        self.assertNotIn('"canonical"', result.stdout)
        self.assertEqual(os.readlink(self.runtime / 'current'), prior_current)

    def check_saved_machine_release_update(self, *options):
        self.assertEqual(self.install().returncode, 0)
        release = self.runtime / 'releases' / SHA
        command = release / 'Tools/Codespaces/termux_controller.sh'
        # Stub Python only at the controller boundary; execute the actual
        # installer, checksum checks, manifest parser and shortcut launcher.
        self.write_tool('python3', """
import os, sys
if len(sys.argv)>1 and sys.argv[1].endswith('/switch_controller.py'):
    print('CONTROLLER:' + sys.argv[1] + ':' + ' '.join(sys.argv[2:]))
    raise SystemExit(0)
os.execv(sys.executable,[sys.executable,*sys.argv[1:]])
""")
        new_sha='b' * 40
        manifest=json.dumps({'schema':1,'repository_id':1476186335,'owner_id':362433507,
            'source_sha':new_sha,'installer_sha256':hashlib.sha256(INSTALLER.read_bytes()).hexdigest()})
        result=subprocess.run(['bash',str(command),'codespace',*options],
            env={**self.environment,'TEST_SOURCE_SHA':new_sha,'TEST_RELEASE_MANIFEST':manifest},
            text=True,capture_output=True,timeout=40)
        self.assertEqual(result.returncode,0,result.stdout+result.stderr)
        self.assertEqual((self.runtime/'current/SOURCE_SHA').read_text().strip(),new_sha)
        self.assertIn('/releases/'+new_sha+'/',str((self.runtime/'current').resolve())+'/')
        self.assertIn('CONTROLLER:'+str(self.runtime/'current/Tools/Codespaces/switch_controller.py')+':codespace '+' '.join(options),result.stdout)
        self.assert_old_state_preserved()
        before=len(self.commands())
        repeat=subprocess.run(['bash',str(self.runtime/'current/Tools/Codespaces/termux_controller.sh'),'codespace',*options],
            env={**self.environment,'TEST_SOURCE_SHA':new_sha,'TEST_RELEASE_MANIFEST':manifest},
            text=True,capture_output=True,timeout=15)
        self.assertEqual(repeat.returncode,0,repeat.stdout+repeat.stderr)
        self.assertEqual(len(self.commands()[before:]),1)

    def test_resume_updates_only_reviewed_release_and_uses_new_controller(self):
        self.check_saved_machine_release_update('--resume')

    def test_recovery_only_after_successful_saved_cd(self):
        self.write_tool("python3", """
import os, sys
if sys.argv[1].endswith("switch_controller.py"):
    print("CD")
    sys.exit(int(os.environ.get("RC",0)))
assert sys.argv[1] == "-I" and sys.argv[2].endswith("termux_ga.py")
assert sys.argv[3:] == ["recover"] and sys.stdin.read() == ""
print("RECOVER")
sys.exit(1)
""")
        command = ["bash", str(ROOT/"Tools/Codespaces/termux_controller.sh"), "codespace"]
        def run(option, rc=0):
            result = subprocess.run([*command, option], env={**self.environment, "RC": str(rc)},
                                    text=True, capture_output=True, timeout=10)
            self.assertEqual(result.returncode, rc)
            return result.stdout.splitlines()
        self.assertEqual(run("--resume"), ["CD"])
        marker = self.home/".config/aaris-ai/repos/1476186335/ga-selection.json"
        marker.parent.mkdir(parents=True, exist_ok=True)
        marker.write_text('"saved"')
        self.assertEqual(run("--resume"), ["CD", "RECOVER"])
        self.assertEqual(run("--terminal"), ["CD", "RECOVER"])
        self.assertEqual(run("--terminal", 2), ["CD"])
        self.assertEqual(run("--status"), ["CD"])

    def test_terminal_updates_reviewed_release_without_account_operations(self):
        self.check_saved_machine_release_update('--terminal')

    def test_explicit_detach_updates_without_dropping_the_opt_in(self):
        self.check_saved_machine_release_update('--terminal', '--detach-stale')

    def test_unrecognized_detach_combinations_do_not_update_the_release(self):
        current = self.runtime / 'current'
        current.mkdir(parents=True)
        (current / 'SOURCE_SHA').write_text(SHA + '\n')
        self.write_tool('python3', """
import os, sys
if len(sys.argv)>1 and sys.argv[1].endswith('/switch_controller.py'):
    raise SystemExit(2)
os.execv(sys.executable,[sys.executable,*sys.argv[1:]])
""")
        for arguments in (['codespace', '--resume', '--detach-stale'],
                          ['codespace', '--terminal', '--detach-stale', 'extra'],
                          ['codespace', '--detach-stale', '--terminal'],
                          ['cf', '--terminal', '--detach-stale']):
            with self.subTest(arguments=arguments):
                result = subprocess.run(['bash', str(ROOT / 'Tools/Codespaces/termux_controller.sh'),
                                         *arguments], env=self.environment,
                                        text=True, capture_output=True, timeout=10)
                self.assertEqual(result.returncode, 2, result.stdout + result.stderr)
                self.assertEqual(self.commands(), [])

    def test_terminal_shortcuts_forward_without_changing_directory_navigation(self):
        script = '''
source "$1"
_aaris_control() { printf 'FORWARDED:%s\\n' "$*"; }
CD --terminal
cd --terminal
CD --terminal --detach-stale
cd --terminal --detach-stale
cd "$TMPDIR"
[[ "$PWD" == "$TMPDIR" ]] || exit 81
'''
        result = subprocess.run(['bash', '--noprofile', '--norc', '-ic', script, 'test',
                                 str(ROOT / 'Tools/Codespaces/termux_functions.sh')],
                                env=self.environment, text=True, capture_output=True, timeout=10)
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertEqual(result.stdout.splitlines().count('FORWARDED:codespace --terminal'), 2)
        self.assertEqual(result.stdout.splitlines().count('FORWARDED:codespace --terminal --detach-stale'), 2)
        self.assertEqual(self.commands(), [])

    def test_common_switch_lock_blocks_installation_before_downloads(self):
        lock = self.home / '.config/aaris-ai/switch.lock'
        with lock.open('w') as held:
            fcntl.flock(held.fileno(), fcntl.LOCK_EX | fcntl.LOCK_NB)
            result = self.install()
        self.assertEqual(result.returncode, 75, result.stdout + result.stderr)
        self.assertFalse(any(call['tool'] == 'curl' for call in self.commands()))
        self.assertFalse(any(call['tool'] == 'pkg' for call in self.commands()))
        self.assertEqual((self.home / '.bashrc').read_text(), self.old_rc)
        self.assert_old_state_preserved()

    def test_standalone_compatibility_wrappers_bootstrap_and_select_new_controller(self):
        standalone = self.root / 'standalone'
        standalone.mkdir()
        for name in ('termux_cloudflare_switch.sh', 'termux_switch.sh', 'termux_move_next_codespace.sh'):
            with self.subTest(wrapper=name):
                path = standalone / name
                path.write_bytes((ROOT / 'Tools/Codespaces' / name).read_bytes())
                result = subprocess.run(['bash', str(path), '--status'], env=self.environment,
                                        text=True, capture_output=True, timeout=30)
                self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
                self.assertIn('"canonical": "' + REPOSITORY + '"', result.stdout)
                self.assertNotIn('PRIVATE_OLD_', result.stdout + result.stderr)
                self.assert_old_state_preserved()
        bootstrap = [call for call in self.commands()
                     if call.get('url', '').endswith('/main/Tools/Codespaces/install_termux_commands.sh')]
        self.assertEqual(len(bootstrap), 1)


if __name__ == '__main__':
    unittest.main()
