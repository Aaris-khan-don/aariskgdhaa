#!/usr/bin/env python3
"""Execute the real Termux bridge against offline providers and an isolated SSH host.

The remote Python installer and canonical Git helper really execute. Only the
provider transports are replaced; no GitHub, network, or real account is used.
"""
import base64
import json
import os
from pathlib import Path
import shutil
import subprocess
import sys
import tempfile
import unittest

HERE = Path(__file__).resolve().parent
CANONICAL = 'sundamunda299-rok/Unity-Game-Aris'
SOURCE = 'b' * 40
MACHINE = 'canonical-direct-codespace'
OWNER_TOKEN = 'gho_OWNER_ONLY_TEST_CANARY_9e583be2'
HOST_TOKEN = 'gho_HOST_ONLY_TEST_CANARY_cad76813'

PROVIDER = r'''
import base64,json,os,pathlib,re,shlex,shutil,subprocess,sys
root=pathlib.Path(os.environ['BRIDGE_TEST_ROOT'])
config=json.loads((root/'fixture.json').read_text())
tool=pathlib.Path(sys.argv[0]).name
args=sys.argv[1:]
def record(value):
 with (root/'calls.jsonl').open('a') as output:
  output.write(json.dumps(value,sort_keys=True)+'\n')
def fail(message):
 raise SystemExit('OFFLINE_FIXTURE: '+message)
if tool=='pkg':
 raise SystemExit(0)
if tool=='curl':
 urls=[arg for arg in args if arg.startswith('https://')]
 expected='https://raw.githubusercontent.com/'+config['canonical']+'/'+config['source']+'/Tools/Codespaces/canonical_git.sh'
 if urls!=[expected]: fail('unpinned or unexpected source URL')
 shutil.copyfile(config['helper'],args[args.index('-o')+1])
 record({'tool':'curl','url':urls[0]})
 raise SystemExit(0)
if tool=='getent':
 if args!=['passwd',str(os.getuid())]: fail('unexpected passwd query')
 print('vscode:x:'+str(os.getuid())+':'+str(os.getgid())+'::'+config['remote_home']+':/bin/bash')
 raise SystemExit(0)
if tool=='git':
 record({'tool':'git','args':args,'ssh_command':os.environ.get('GIT_SSH_COMMAND','')})
 if args[:2]==['lfs','version']:
  print('git-lfs/offline-fixture');raise SystemExit(0)
 if args and args[0]=='ls-remote':
  key=config['remote_home']+'/.config/aaris-ai/canonical-deploy-key-'+str(config.get('repo_id',1476186335))
  if key not in os.environ.get('GIT_SSH_COMMAND',''): fail('repository-only key was not used')
  if 'HostName=github.com' not in os.environ.get('GIT_SSH_COMMAND','') or 'HostKeyAlias=github.com' not in os.environ.get('GIT_SSH_COMMAND',''): fail('scoped alias is not bound to GitHub')
  if any(name in os.environ for name in ('GH_TOKEN','GITHUB_TOKEN','GH_CONFIG_DIR')): fail('phone authentication entered remote Git')
  ref='refs/heads/'+config.get('branch','main')
  if args[-1]!=ref: fail('Git verified the wrong branch')
  print(config['source']+'\t'+ref);raise SystemExit(0)
 os.execv(config['real_git'],['git',*args])
if tool!='gh': fail('unknown fake provider')
if any(name in os.environ for name in ('GH_TOKEN','GITHUB_TOKEN')): fail('ambient token overrode saved profile')
profile=pathlib.Path(os.environ.get('GH_CONFIG_DIR',''))
identity=json.loads((profile/'fixture-credential.json').read_text())
login=identity['login']
record({'tool':'gh','args':args,'login':login})
if args[:2]==['api','user']:
 print(config.get('owner_id',362433507) if args[-1]=='.id' else login);raise SystemExit(0)
if args[:2]==['api','repos/'+config.get('main_repository',config['canonical'])]:
 print(config.get('repo_owner_id',362433507) if args[-1]=='.owner.id' else config.get('repo_id',1476186335));raise SystemExit(0)
if args[:2]==['repo','view']:
 if login!=config.get('main_owner','sundamunda299-rok') or args[2]!=config.get('main_repository',config['canonical']): fail('repository authority mismatch')
 print('ADMIN');raise SystemExit(0)
if args[:2]==['codespace','list']:
 if login!='hosting-secondary': fail('owner authentication used to select Codespace')
 print(json.dumps(config['machines']));raise SystemExit(0)
if args[:2]==['codespace','ssh']:
 if login!='hosting-secondary' or args[args.index('-c')+1]!=config['machine']: fail('wrong SSH authority or target')
 payload=sys.stdin.read()
 command=args[args.index('--')+1:]
 if len(command)!=1: fail('unexpected SSH command argument count')
 parsed=shlex.split(command[0])
 if parsed[:2]!=['python3','-c'] or len(parsed)!=3: fail('unexpected remote command')
 encoded=re.search(r'base64\.b64decode\("([A-Za-z0-9+/=]+)"\)',parsed[2])
 if not encoded: fail('remote script not encoded as expected')
 decoded=base64.b64decode(encoded.group(1)).decode()
 incoming=base64.b64decode(payload.splitlines()[0]).decode() if payload.strip() and not payload.startswith('"') else ''
 remote_env={name:os.environ[name] for name in ('PATH','BRIDGE_TEST_ROOT')}
 remote_env.update(HOME=config['wrong_home'],LC_ALL='C',GIT_CONFIG_GLOBAL='/dev/null',GIT_CONFIG_NOSYSTEM='1')
 record({'tool':'ssh-boundary','login':login,'args':command,'stdin':payload,
         'decoded_command':decoded,'decoded_payload':incoming,'environment':remote_env})
 # Model the remote account's OS home independently of the inherited HOME.
 # The received installer/helper execute unmodified within the fixture tree.
 bootstrap=('import os,pwd,types; '
            'pwd.getpwuid=lambda uid:types.SimpleNamespace(pw_dir='+repr(config['remote_home'])+'); '
            'exec(compile('+repr(parsed[2])+',"ssh-received","exec"))')
 result=subprocess.run([sys.executable,'-c',bootstrap],input=payload,text=True,
  capture_output=True,cwd=config.get('ssh_cwd',config['project']),env=remote_env)
 sys.stdout.write(result.stdout);sys.stderr.write(result.stderr)
 raise SystemExit(result.returncode)
if args and args[0]=='api' and any('/keys' in arg for arg in args):
 if login!=config.get('main_owner','sundamunda299-rok'): fail('hosting token used for deploy-key registration')
 if not any(arg.startswith('repos/'+config.get('main_repository',config['canonical'])+'/keys') for arg in args):
  fail('registered on the wrong repo')
 path=root/'registered-keys.json'
 keys=json.loads(path.read_text()) if path.exists() else []
 if '--method' in args:
  if args[args.index('--method')+1]!='POST': fail('unexpected key mutation')
  key=next(arg[4:] for arg in args if arg.startswith('key='))
  if not key.startswith('ssh-ed25519 '): fail('non-public credential sent to GitHub')
  keys.append({'key':key,'read_only':False});path.write_text(json.dumps(keys))
  print('false')
 else:
  print(json.dumps(keys))
 raise SystemExit(0)
fail('unexpected GitHub operation')
'''


class GitBridgeIntegrationTests(unittest.TestCase):
    def setUp(self):
        for name in ('bash', 'git', 'jq', 'ssh-keygen', 'base64'):
            if not shutil.which(name):
                self.skipTest(name + ' is required for the offline shell integration test')
        self.temp = tempfile.TemporaryDirectory(prefix='aaris-git-bridge-test-', dir='/tmp')
        self.addCleanup(self.temp.cleanup)
        self.root = Path(self.temp.name)
        self.bin = self.root / 'bin'
        self.home = self.root / 'phone-home'
        self.remote = self.root / 'remote-home'
        self.wrong_home = self.root / 'inherited-home-must-stay-empty'
        self.project = self.root / 'remote-project'
        self.master = self.home / 'master-profile'
        self.host = self.home / 'hosting-profile'
        for folder in (self.bin, self.home, self.remote, self.wrong_home, self.project, self.master, self.host):
            folder.mkdir(parents=True, mode=0o700, exist_ok=True)
        for folder, login, token in ((self.master, 'sundamunda299-rok', OWNER_TOKEN),
                                     (self.host, 'hosting-secondary', HOST_TOKEN)):
            path = folder / 'fixture-credential.json'
            path.write_text(json.dumps({'login': login, 'token': token}))
            path.chmod(0o600)
        self.real_git = shutil.which('git')
        subprocess.run([self.real_git, 'init', '-q', '-b', 'main', str(self.project)], check=True)
        (self.project / 'Assets').mkdir()
        (self.project / 'Assets/.gitkeep').write_text('')
        (self.project / 'ProjectSettings').mkdir()
        (self.project / 'ProjectSettings/ProjectVersion.txt').write_text('m_EditorVersion: 6000.3.26f1\n')
        subprocess.run([self.real_git, '-C', str(self.project), 'add', '.'], check=True)
        subprocess.run([self.real_git, '-C', str(self.project), '-c', 'user.name=Offline Fixture',
                        '-c', 'user.email=fixture@example.invalid', '-c', 'commit.gpgsign=false',
                        'commit', '-q', '-m', 'local fixture'], check=True)
        self.config = {'canonical': CANONICAL, 'source': SOURCE, 'machine': MACHINE,
                       'helper': str(HERE / 'canonical_git.sh'), 'project': str(self.project),
                       'remote_home': str(self.remote), 'wrong_home': str(self.wrong_home),
                       'real_git': self.real_git,
                       'machines': [{'name': MACHINE, 'state': 'Available', 'repository': CANONICAL}]}
        self.fixture = self.root / 'fixture.json'
        self.fixture.write_text(json.dumps(self.config))
        for name in ('gh', 'curl', 'pkg', 'getent', 'git'):
            target = self.bin / name
            target.write_text('#!' + sys.executable + '\n' + PROVIDER)
            target.chmod(0o700)
        self.env = {key: value for key, value in os.environ.items()
                    if not key.startswith(('GH_', 'GITHUB_', 'AARIS_', 'GIT_'))}
        self.env.update(HOME=str(self.home), PATH=str(self.bin) + ':' + os.environ['PATH'],
                        BRIDGE_TEST_ROOT=str(self.root), AARIS_MASTER_AUTH_DIR=str(self.master),
                        AARIS_CODESPACE_AUTH_DIR=str(self.host), AARIS_CODESPACE_NAME=MACHINE,
                        AARIS_SOURCE_SHA=SOURCE, AARIS_PROJECT_DIR=str(self.project),
                        GH_TOKEN='UNRELATED_AMBIENT_TOKEN_TEST_CANARY',
                        GIT_CONFIG_GLOBAL='/dev/null', GIT_CONFIG_NOSYSTEM='1')

    def invoke(self):
        return subprocess.run(['bash', str(HERE / 'termux_git_bridge.sh')], env=self.env,
                              stdin=subprocess.DEVNULL, capture_output=True, text=True, timeout=25)

    def calls(self):
        path = self.root / 'calls.jsonl'
        return [json.loads(line) for line in path.read_text().splitlines()] if path.exists() else []

    def test_retired_safe_sync_never_calls_git_or_provider(self):
        for mode in ('status', 'fetch', 'sync'):
            with self.subTest(mode=mode):
                result = subprocess.run(['bash', str(HERE / 'canonical_safe_sync.sh'), mode],
                                        env=self.env, cwd=self.project, capture_output=True,
                                        text=True, timeout=5)
                self.assertEqual(result.returncode, 64, result.stdout + result.stderr)
                self.assertIn('AARIS_SYNC_RETIRED', result.stdout)
        self.assertEqual(self.calls(), [])

    def test_alternate_main_repo_and_branch_use_a_separate_deploy_key(self):
        first = self.invoke()
        self.assertEqual(first.returncode, 0, first.stdout + first.stderr)
        old_helper = self.remote / '.local/share/aaris-git/repos/1476186335/canonical_git.sh'
        old_key = self.remote / '.config/aaris-ai/canonical-deploy-key-1476186335'
        old_bytes = old_helper.read_bytes(), old_key.read_bytes()
        selected = 'backup-owner/Unity-Recovery'
        self.config.update(main_repository=selected, main_owner='backup-owner', repo_id=931,
                           owner_id=762, repo_owner_id=762, branch='release/recovery')
        self.fixture.write_text(json.dumps(self.config))
        (self.master / 'fixture-credential.json').write_text(
            json.dumps({'login': 'backup-owner', 'token': OWNER_TOKEN}))
        self.env.update(AARIS_MAIN_REPOSITORY=selected, AARIS_MAIN_REPOSITORY_ID='931',
                        AARIS_MAIN_OWNER_ID='762', AARIS_MAIN_BRANCH='release/recovery')
        result = self.invoke()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('AARIS_SYNC_CANONICAL_BRANCH=release/recovery', result.stdout)
        self.assertIn('AARIS_SYNC_CANONICAL_REMOTE=git@github-aaris-master-931:'+selected+'.git', result.stdout)
        self.assertEqual((old_helper.read_bytes(), old_key.read_bytes()), old_bytes)

    def test_immutable_detached_codespace_can_verify_without_branch_mutations(self):
        head = subprocess.run([self.real_git, '-C', str(self.project), 'rev-parse', 'HEAD'],
                              capture_output=True, text=True, check=True).stdout.strip()
        subprocess.run([self.real_git, '-C', str(self.project), 'checkout', '-q', '--detach', head],
                       check=True)
        result = self.invoke()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('AARIS_SYNC_BRANCH=DETACHED', result.stdout)
        self.assertIn('AARIS_SYNC_HEAD=' + head[:7], result.stdout)
        self.assertIn('AARIS_SYNC_CANONICAL_DEPLOY_KEY_VERIFIED', result.stdout)
        self.assertNotIn('AARIS_SYNC_DETACHED_HEAD_REFUSED', result.stdout)
        helper = self.remote / '.local/share/aaris-git/repos/1476186335/canonical_git.sh'
        remote_env = {key: value for key, value in self.env.items()
                      if key not in ('GH_TOKEN', 'GITHUB_TOKEN', 'GH_CONFIG_DIR')}
        for mode in ('pull', 'publish', 'push-main'):
            with self.subTest(mode=mode):
                mutation = subprocess.run(['bash', str(helper), mode], env=remote_env,
                                          capture_output=True, text=True, timeout=5)
                self.assertEqual(mutation.returncode, 25, mutation.stdout + mutation.stderr)
        self.assertEqual(subprocess.run([self.real_git, '-C', str(self.project), 'rev-parse', 'HEAD'],
                                        capture_output=True, text=True, check=True).stdout.strip(), head)
        self.assertFalse(any(event['tool'] == 'git' and
                             any(arg in event['args'] for arg in ('fetch', 'pull', 'push'))
                             for event in self.calls()))

    def test_canonical_direct_codespace_uses_repo_key_without_owner_token_over_ssh(self):
        old_files = {
            self.remote / '.config/aaris-ai/canonical-deploy-key': b'old repository private key stays untouched\n',
            self.remote / '.config/aaris-ai/canonical-deploy-key.pub': b'old repository public key stays untouched\n',
            self.remote / '.local/share/aaris-git/canonical_git.sh': b'old repository helper stays untouched\n',
        }
        for path, data in old_files.items():
            path.parent.mkdir(parents=True, exist_ok=True)
            path.write_bytes(data)
        subprocess.run([self.real_git,'-C',str(self.project),'remote','add','aaris-master',
                        'git@github.com:sundamunda289-art/Unity-Game-Aris.git'],check=True)
        result = self.invoke()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('AARIS_GIT_BRIDGE_READY', result.stdout)
        self.assertIn('AARIS_SYNC_CANONICAL_DEPLOY_KEY_VERIFIED', result.stdout)
        key = self.remote / '.config/aaris-ai/canonical-deploy-key-1476186335'
        self.assertTrue(key.is_file())
        self.assertEqual(key.stat().st_mode & 0o777, 0o600)
        self.assertFalse(any(self.wrong_home.iterdir()))
        self.assertEqual((self.remote / '.local/share/aaris-git/repos/1476186335/canonical_git.sh').read_bytes(),
                         (HERE / 'canonical_git.sh').read_bytes())
        for path, data in old_files.items():
            self.assertEqual(path.read_bytes(), data)
        self.assertEqual(subprocess.run([self.real_git,'-C',str(self.project),'remote','get-url','aaris-master'],
                                        capture_output=True,text=True,check=True).stdout.strip(),
                         'git@github.com:sundamunda289-art/Unity-Game-Aris.git')
        self.assertEqual(subprocess.run([self.real_git,'-C',str(self.project),'remote','get-url','aaris-master-1476186335'],
                                        capture_output=True,text=True,check=True).stdout.strip(),
                         'git@github-aaris-master-1476186335:sundamunda299-rok/Unity-Game-Aris.git')
        events = self.calls()
        ssh = [event for event in events if event['tool'] == 'ssh-boundary']
        self.assertEqual(len(ssh), 2)
        self.assertTrue(all(event['login'] == 'hosting-secondary' for event in ssh))
        boundary = json.dumps(ssh)
        for token in (OWNER_TOKEN, HOST_TOKEN):
            self.assertNotIn(token, boundary)
            self.assertNotIn(base64.b64encode(token.encode()).decode(), boundary)
            self.assertNotIn(token, result.stdout + result.stderr)
        for event in ssh:
            self.assertFalse(any(name in event['environment'] for name in ('GH_TOKEN', 'GITHUB_TOKEN', 'GH_CONFIG_DIR')))
        registrations = [event for event in events if event['tool'] == 'gh' and '--method' in event['args']]
        self.assertEqual(len(registrations), 1)
        self.assertEqual(registrations[0]['login'], 'sundamunda299-rok')
        self.assertFalse(any(event['tool'] == 'git' and ('fetch' in event['args'] or 'pull' in event['args']) for event in events))
        first_key = key.read_bytes()
        rerun = self.invoke()
        self.assertEqual(rerun.returncode, 0, rerun.stdout + rerun.stderr)
        self.assertIn('EXISTING_WRITE_DEPLOY_KEY_REUSED', rerun.stdout)
        self.assertEqual(key.read_bytes(), first_key)
        registrations = [event for event in self.calls() if event['tool'] == 'gh' and '--method' in event['args']]
        self.assertEqual(len(registrations), 1, 'resume must not register another key')

    def test_unrelated_same_name_repository_stops_before_ssh(self):
        self.config['machines'][0]['repository'] = 'unrelated-owner/Unity-Game-Aris'
        self.fixture.write_text(json.dumps(self.config))
        result = self.invoke()
        self.assertEqual(result.returncode, 11)
        self.assertIn('AARIS_GIT_BRIDGE_EXACT_MACHINE_NOT_READY', result.stdout)
        self.assertFalse(any(event['tool'] == 'ssh-boundary' for event in self.calls()))
        self.assertFalse((self.remote / '.config/aaris-ai/canonical-deploy-key-1476186335').exists())

    def test_repository_numeric_identity_mismatch_stops_before_ssh(self):
        for field in ('owner_id', 'repo_id', 'repo_owner_id'):
            with self.subTest(field=field):
                self.config[field] = 999
                self.fixture.write_text(json.dumps(self.config))
                result = self.invoke()
                self.assertEqual(result.returncode, 6, result.stdout + result.stderr)
                self.assertIn('REPOSITORY_IDENTITY_MISMATCH', result.stdout)
                self.config.pop(field)
        self.assertFalse(any(event['tool'] == 'ssh-boundary' for event in self.calls()))

    def test_explicit_project_beats_remote_current_directory_and_accepts_new_hosting_fork(self):
        other = self.root / 'old-project'
        other.mkdir()
        self.config['ssh_cwd'] = str(other)
        self.config['machines'][0]['repository'] = 'hosting-secondary/Unity-Game-Aris'
        self.fixture.write_text(json.dumps(self.config))
        result = self.invoke()
        self.assertEqual(result.returncode, 0, result.stdout + result.stderr)
        self.assertIn('AARIS_SYNC_PROJECT=' + str(self.project), result.stdout)
        self.assertEqual(list(other.iterdir()), [])

    def test_old_repository_duplicate_and_stopped_machine_are_rejected(self):
        valid = {'name': MACHINE, 'state': 'Available', 'repository': CANONICAL}
        for machines in ([{**valid, 'repository':'sundamunda289-art/Unity-Game-Aris'}],
                         [valid, valid], [{**valid, 'state':'Shutdown'}]):
            with self.subTest(machines=machines):
                self.config['machines'] = machines
                self.fixture.write_text(json.dumps(self.config))
                result = self.invoke()
                self.assertEqual(result.returncode, 11, result.stdout + result.stderr)
        self.assertFalse(any(event['tool'] == 'ssh-boundary' for event in self.calls()))


if __name__ == '__main__':
    unittest.main()
