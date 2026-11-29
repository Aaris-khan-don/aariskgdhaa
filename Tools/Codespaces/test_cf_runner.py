#!/usr/bin/env python3
"""Offline fault-injection tests; no Cloudflare/GitHub account or network calls."""
import argparse
import contextlib
import fcntl
import hashlib
import http.client
import http.server
import io
import json
import os
from pathlib import Path
import signal
import socket
import subprocess
import sys
import tempfile
import threading
import time
import types
import unittest
from unittest import mock
from urllib.parse import urlencode

ROOT = Path(__file__).resolve().parents[2]
sys.path.insert(0, str(ROOT / 'Tools/Turbo'))

def embedded_module(path, marker, name):
    text = path.read_text()
    source = text.split("<<'" + marker + "'\n", 1)[1].rsplit('\n' + marker, 1)[0]
    module = types.ModuleType(name)
    exec(compile(source, str(path), 'exec'), module.__dict__)
    return module

LINUX = embedded_module(ROOT / 'Tools/Turbo/cloudflare_account_switch_linux.sh', 'AARIS_CF_LINUX_PY', 'linux_runner_under_test')
PHONE = embedded_module(ROOT / 'Tools/Codespaces/termux_cf_runner.sh', 'AARIS_CF_PHONE_PY', 'phone_runner_under_test')

def callback_link(**overrides):
    parameters = {
        'response_type': 'code', 'client_id': '54d11594-84e4-41aa-b438-e81b8fa78ee7',
        'redirect_uri': 'http://localhost:8976/oauth/callback', 'scope': 'account:read offline_access',
        'state': 's' * 32, 'code_challenge': 'c' * 43, 'code_challenge_method': 'S256',
    }
    return 'https://dash.cloudflare.com/oauth2/auth?' + urlencode({**parameters, **overrides})

class Fixture(unittest.TestCase):
    def setUp(self):
        self.temporary = tempfile.TemporaryDirectory(prefix='aaris-cf-runner-test-', dir='/tmp')
        self.root = Path(self.temporary.name)
        self.home = self.root / 'home'
        self.home.mkdir()
        self.home_patch = mock.patch.object(Path, 'home', return_value=self.home)
        self.home_patch.start()
        self.base = self.root / 'state'
        self.environment = {
            'AARIS_CF_RUNNER_STATE': str(self.base),
            'AARIS_CF_OPERATION_ID': 'operation_test_0123',
            'AARIS_SOURCE_SHA': 'a' * 40,
            'AARIS_WATCH_HASH': 'b' * 64,
            'AARIS_PROBE_HASH': 'c' * 64,
            'PATH': os.environ.get('PATH', '/usr/bin:/bin'),
        }

    def tearDown(self):
        self.home_patch.stop()
        self.temporary.cleanup()

    def phone(self, **changes):
        values = dict(operation='operation_test_0123', source_sha='a' * 40,
                      watch_hash='b' * 64, probe_hash='c' * 64, account=None,
                      output=str(self.root / 'output.json'), mode=None, action=None,
                      resume=False)
        values.update(changes)
        with mock.patch.dict(os.environ, {'AARIS_CF_RUNNER_STATE': str(self.base)}):
            return PHONE.PhoneRunner(argparse.Namespace(**values), ROOT / 'Tools/Codespaces')

    def fake_linux(self, *, existing_watch=True, resumed=False, health=True, deploy_failure=None):
        environment = dict(self.environment)
        if resumed:
            environment['AARIS_CF_RESUME'] = '1'
        runner = LINUX.LinuxRunner(environment)
        runner.calls = []
        runner.downloads = []
        runner.node = lambda: setattr(runner, 'wrangler', ['mock-wrangler'])
        def download(url, target, expected=None):
            runner.downloads.append(url)
            value = {'name': 'aaris-turbo-unity-game-aris', 'main': './worker.mjs'}
            target.write_text(json.dumps(value) if target.name == 'wrangler.jsonc' else '// fixture')
        runner.download = download
        runner.auth = lambda: setattr(runner, 'account', 'd' * 32)
        runner.resolve_broker = lambda: setattr(runner, 'broker_url', 'https://aaris-turbo-unity-game-aris.example.workers.dev')
        runner.api = mock.Mock(return_value=(
            {'success': True, 'result': [{'name': 'WATCH_TOKEN_HASH'}]} if existing_watch else
            {'success': False, '_http_status': 404, 'errors': [{'code': 10007}]}))
        runner.health_matches = lambda: health
        def run(stage, argv, **kwargs):
            runner.calls.append((stage, argv, kwargs))
            if stage == 'DEPLOY':
                self.assertEqual(json.loads(runner.receipt.read_text())['state'], 'DEPLOY_REQUESTED')
                keys_file = Path(argv[argv.index('--secrets-file') + 1])
                runner.deploy_keys = json.loads(keys_file.read_text())
                self.assertEqual(keys_file.stat().st_mode & 0o777, 0o600)
                if deploy_failure:
                    raise deploy_failure
            if stage == 'SECRET_NAMES_VERIFY':
                return json.dumps([{'name': 'WATCH_TOKEN_HASH'}] if existing_watch else [])
            return ''
        runner.run = run
        return runner

class DeploymentTests(Fixture):
    def test_android_begins_with_browser_callback_behind_loopback_relay(self):
        runner = LINUX.LinuxRunner({**self.environment, 'AARIS_CF_LOCAL_BROWSER': '1'})
        runner.wrangler = ['mock-wrangler']
        runner.run = mock.Mock()
        with mock.patch.object(LINUX.CallbackRelay, 'serve', return_value=contextlib.nullcontext()):
            runner.login()
        runner.run.assert_called_once()
        stage, argv = runner.run.call_args.args
        relay = runner.run.call_args.kwargs['callback']
        self.assertEqual(stage, 'CALLBACK_LOGIN')
        self.assertEqual(argv, ['mock-wrangler', 'login', '--browser=false', '--callback-host=127.0.0.1',
                               '--callback-port=' + str(relay.address[1])])
        self.assertTrue(runner.run.call_args.kwargs['oauth'])

    def test_busy_callback_does_not_open_a_browser_and_tries_device_flow_once(self):
        runner = LINUX.LinuxRunner({**self.environment, 'AARIS_CF_LOCAL_BROWSER': '1'})
        runner.wrangler = ['mock-wrangler']
        runner.run = mock.Mock()
        with socket.socket() as occupied:
            occupied.bind(('127.0.0.1', 0))
            occupied.listen()
            with mock.patch.object(LINUX, 'CALLBACK_ADDRESS', occupied.getsockname()):
                runner.login()
        runner.run.assert_called_once_with('BROWSER_LOGIN',
            ['mock-wrangler', 'login', '--device', '--browser=false'], oauth=True)

    def test_no_second_login_prompt_after_callback_shown_in_current_run(self):
        runner = LINUX.LinuxRunner({**self.environment, 'AARIS_CF_LOCAL_BROWSER': '1'})
        def user_timed_out():
            runner.login_prompt_sent = True
            raise LINUX.RunnerError('LOGIN_CODE_EXPIRED')
        runner.login_callback = mock.Mock(side_effect=user_timed_out)
        runner.login_device = mock.Mock()
        with self.assertRaisesRegex(LINUX.RunnerError, 'LOGIN_CODE_EXPIRED'):
            runner.login()
        runner.login_device.assert_not_called()

    def test_next_cf_uses_device_after_callback_timeout(self):
        runner = LINUX.LinuxRunner({**self.environment, 'AARIS_CF_LOCAL_BROWSER': '1', 'AARIS_CF_RESUME': '1'})
        (runner.logs / 'callback_login.log').write_text('AARIS_CF_LOGIN_CALLBACK_NOT_RECEIVED\n')
        runner.login_device = mock.Mock()
        runner.login_callback = mock.Mock()
        runner.login()
        runner.login_device.assert_called_once_with()
        runner.login_callback.assert_not_called()

    def test_private_wrangler_diagnostic_provides_http_status(self):
        runner = LINUX.LinuxRunner(self.environment)
        runner.wrangler = ['mock-wrangler']
        def provider_error(stage, argv, **kwargs):
            (runner.logs / 'browser_login.log').write_text('Private output from Wrangler')
            debug = Path(runner.environment['WRANGLER_LOG_PATH'])
            debug.write_text('OAuth error: HTTP 403 Forbidden\nprivate data')
            raise LINUX.RunnerError('BROWSER_LOGIN_FAILED')
        runner.run = mock.Mock(side_effect=provider_error)
        with self.assertRaisesRegex(LINUX.RunnerError, 'LOGIN_HTTP_REJECTED') as failure:
            runner.login_device()
        self.assertEqual(failure.exception.http_status, 403)
        self.assertEqual(list(runner.logs.glob('login-*.log')), [])
        runner.run.assert_called_once()

    def test_callback_url_is_emitted_after_child_opens_loopback(self):
        runner = LINUX.LinuxRunner(self.environment)
        runner.tmp = self.root
        url = callback_link()
        with socket.socket() as probe:
            probe.bind(('127.0.0.1', 0))
            address = probe.getsockname()
        child = (
            "import socket,time;"
            f"print('Visit this link to authenticate: ' + {url!r}, flush=True);"
            "time.sleep(0.1);"
            "listener=socket.socket();"
            f"listener.bind({address!r});listener.listen();listener.settimeout(4);"
            "connection,peer=listener.accept();connection.close();listener.close();"
        )
        stream = io.StringIO()
        callback = LINUX.CallbackRelay(address)
        with contextlib.redirect_stdout(stream):
            runner.run('CALLBACK_LOGIN', [sys.executable, '-c', child], oauth=True, callback=callback)
        self.assertIn('AARIS_CF_AUTH_URL=' + url + '\n', stream.getvalue())
        self.assertNotIn('AARIS_CF_AUTH_CODE=', stream.getvalue())
        self.assertEqual(callback.state, 's' * 32)

    def test_browser_relay_forwards_only_current_callback_with_connection_close(self):
        calls = []
        consent = 'https://welcome.developers.workers.dev/wrangler-oauth-consent-granted'

        class Wrangler(http.server.BaseHTTPRequestHandler):
            def log_message(self, *args):
                pass

            def do_GET(self):
                calls.append((self.path, self.headers.get('Connection')))
                self.send_response(307)
                self.send_header('Location', consent)
                self.end_headers()

        server = http.server.ThreadingHTTPServer(('127.0.0.1', 0), Wrangler)
        thread = threading.Thread(target=server.serve_forever, kwargs={'poll_interval': 0.05}, daemon=True)
        thread.start()
        self.addCleanup(server.server_close)
        self.addCleanup(server.shutdown)
        relay = LINUX.CallbackRelay(server.server_address)
        relay.state = 'fixture-state'
        stream = io.StringIO()
        with mock.patch.object(LINUX, 'CALLBACK_ADDRESS', ('127.0.0.1', 0)), \
                contextlib.redirect_stdout(stream), relay.serve() as port:
            def browser(path):
                with contextlib.closing(http.client.HTTPConnection('127.0.0.1', port, timeout=2)) as connection:
                    connection.request('GET', path, headers={'Host': f'localhost:{port}'})
                    with connection.getresponse() as response:
                        return response.status, response.getheader('Location')

            with socket.create_connection(('127.0.0.1', port), timeout=2):
                self.assertEqual(browser('/favicon.ico')[0], 404)
                self.assertEqual(browser('/oauth/callback?code=fixture&state=other')[0], 400)
                self.assertIsNone(relay.received_at)
                path = '/oauth/callback?code=fixture&state=fixture-state'
                self.assertEqual(browser(path), (307, consent))
                self.assertEqual(browser(path)[0], 409)
        self.assertEqual(calls, [(path, 'close')])
        self.assertIn('AARIS_CF_CALLBACK_RECEIVED', stream.getvalue())
        self.assertNotIn('fixture-state', stream.getvalue())

    def test_callback_wait_reports_missing_browser_or_stalled_token_exchange(self):
        runner = LINUX.LinuxRunner(self.environment)
        runner.tmp = self.root
        runner.wrangler = [sys.executable]
        program = "import time;print('Visit this link to authenticate: ' + " + repr(callback_link()) + ",flush=True);time.sleep(20)"
        for arrived, expected in ((False, 'LOGIN_CALLBACK_NOT_RECEIVED'), (True, 'LOGIN_TOKEN_EXCHANGE_TIMEOUT')):
            with self.subTest(arrived=arrived):
                relay = LINUX.CallbackRelay(('127.0.0.1', 0))
                def listener(_):
                    if arrived:
                        relay.received_at = time.monotonic()
                with mock.patch.object(runner, 'await_callback_listener', side_effect=listener), \
                        mock.patch.object(LINUX, 'CALLBACK_WAIT_SECONDS', 0.15), \
                        mock.patch.object(LINUX, 'CALLBACK_EXCHANGE_SECONDS', 0.15), \
                        contextlib.redirect_stdout(io.StringIO()), self.assertRaises(LINUX.RunnerError) as caught:
                    runner.login_attempt('CALLBACK_LOGIN', ['-c', program], callback=relay)
                self.assertEqual(caught.exception.category, expected)
                self.assertIsNotNone(runner.child.returncode)
                if not arrived:
                    self.assertIn('AARIS_CF_LOGIN_CALLBACK_NOT_RECEIVED', (runner.logs / 'callback_login.log').read_text())

    def test_truncated_worker_response_retries_via_pinned_github_contents(self):
        runner = LINUX.LinuxRunner(self.environment)
        prefix = f'https://raw.githubusercontent.com/{LINUX.REPOSITORY}/{runner.source}/Tools/Turbo/'
        api = f'https://api.github.com/repos/{LINUX.REPOSITORY}/contents/Tools/Turbo/'

        def response(url, content, declared_length):
            body = io.BytesIO(content)
            body.url = url
            body.headers = {'Content-Length': str(declared_length)}
            return body

        raw = prefix + 'wrangler.jsonc'
        fallback = api + 'wrangler.jsonc?ref=' + runner.source
        next_file = api + 'worker.mjs?ref=' + runner.source
        supplied = [response(raw, b'part', 8), response(fallback, b'complete', 8),
                    response(next_file, b'next', 4)]
        config = self.root / 'wrangler.jsonc'
        with mock.patch.object(LINUX.urllib.request, 'urlopen', side_effect=supplied) as request:
            runner.download(raw, config)
            runner.download(prefix + 'worker.mjs', self.root / 'worker.mjs')
        self.assertEqual(config.read_bytes(), b'complete')
        self.assertEqual([call.args[0].full_url for call in request.call_args_list], [raw, fallback, next_file])
        self.assertEqual(request.call_args_list[1].args[0].get_header('Accept'), 'application/vnd.github.raw+json')

    def test_device_login_links_split_prompt_and_does_not_retry_after_code(self):
        prompt = (
            "To authorize Wrangler, please visit:\n\n"
            "  https://dash.cloudflare.com/oauth2/device\n\n"
            "and enter the code:\n\n  AbCd-1234\n"
        )
        self.assertEqual(LINUX.device_authorization(prompt),
                         ('https://dash.cloudflare.com/oauth2/device?user_code=AbCd-1234', 'AbCd-1234'))
        self.assertIsNone(LINUX.device_authorization(prompt.replace('dash.cloudflare.com', 'bad.example')))
        self.assertEqual(LINUX.device_authorization(prompt.replace('/device\n', '/device/verify\n')),
                         ('https://dash.cloudflare.com/oauth2/device/verify?user_code=AbCd-1234', 'AbCd-1234'))
        runner = LINUX.LinuxRunner(self.environment)
        runner.wrangler = ['mock-wrangler']
        (runner.logs / 'browser_login.log').write_text(prompt + '\nETIMEDOUT')
        runner.run = mock.Mock(side_effect=LINUX.RunnerError('BROWSER_LOGIN_FAILED', 1))
        with self.assertRaisesRegex(LINUX.RunnerError, 'LOGIN_APPROVAL_UNCONFIRMED'):
            runner.login_device()
        runner.run.assert_called_once()

    def test_device_login_retries_one_confirmed_network_failure_before_code(self):
        runner = LINUX.LinuxRunner(self.environment)
        runner.wrangler = ['mock-wrangler']
        (runner.logs / 'browser_login.log').write_text('request failed: EAI_AGAIN')
        runner.run = mock.Mock(side_effect=[LINUX.RunnerError('BROWSER_LOGIN_FAILED', 1), ''])
        with mock.patch.object(LINUX.time, 'sleep') as sleep:
            runner.login_device()
        self.assertEqual(runner.run.call_count, 2)
        sleep.assert_called_once_with(1)

    def test_legacy_wrangler_cache_is_adopted_and_warm_switch_skips_npx_and_version(self):
        package = self.home / '.npm/_npx/fixture/node_modules/wrangler'
        entry = package / 'bin/wrangler.js'
        entry.parent.mkdir(parents=True)
        entry.write_text('// cached package')
        (package / 'package.json').write_text(json.dumps({
            'name': 'wrangler', 'version': LINUX.WRANGLER_VERSION,
        }))
        root = self.base / 'node-fixture'
        node = str(root / 'bin/node')
        first = LINUX.LinuxRunner(self.environment)
        first.run = mock.Mock(return_value='version')
        first.use_wrangler(root, node)
        first.run.assert_called_once_with('WRANGLER_VERIFY', [node, str(entry), '--version'])

        self.environment['AARIS_CF_OPERATION_ID'] = 'operation_test_next'
        second = LINUX.LinuxRunner(self.environment)
        second.run = mock.Mock()
        second.use_wrangler(root, node)
        second.run.assert_not_called()
        self.assertEqual(second.wrangler, [node, str(entry)])
        self.assertNotEqual(first.profile, second.profile)

    def test_login_runs_before_worker_downloads_and_dry_run(self):
        runner = self.fake_linux()
        auth = runner.auth
        def login():
            self.assertEqual([url.rsplit('/', 1)[-1] for url in runner.downloads], ['wrangler.jsonc'])
            self.assertEqual(runner.calls, [])
            auth()
        runner.auth = login
        runner.prepare()
        self.assertEqual(runner.calls[0][0], 'DEPLOY_PREFLIGHT')

    def test_interrupted_node_download_resumes_from_partial_archive(self):
        name = 'node-package-fixture'
        data = b'partial-finished'
        checksum = hashlib.sha256(data).hexdigest()
        first = LINUX.LinuxRunner(self.environment)
        archive = self.base / (name + '.tar.gz.partial')

        def interrupted(stage, argv):
            self.assertEqual(stage, 'NODE_ARCHIVE_FETCH')
            self.assertEqual(argv[argv.index('--continue-at') + 1], '-')
            archive.write_bytes(b'partial-')
            raise LINUX.Interrupted('CANCELLED', 130)

        first.run = interrupted
        with self.assertRaises(LINUX.Interrupted):
            first.node_archive(name, checksum)
        self.assertEqual(archive.read_bytes(), b'partial-')

        def finish(stage, argv):
            self.assertEqual(archive.read_bytes(), b'partial-')
            self.assertEqual(argv[argv.index('-o') + 1], str(archive))
            with archive.open('ab') as output:
                output.write(b'finished')

        resumed = LINUX.LinuxRunner(self.environment)
        resumed.run = mock.Mock(side_effect=finish)
        self.assertEqual(resumed.node_archive(name, checksum).read_bytes(), data)
        self.assertEqual(resumed.node_archive(name, checksum), archive)
        resumed.run.assert_called_once()

    def test_transient_cloudflare_reads_retry_without_replaying_a_write(self):
        runner = LINUX.LinuxRunner(self.environment)
        runner.account = 'a' * 32
        runner.oauth_token = 'test-token'
        responses = [LINUX.RunnerError('NETWORK_REQUEST_FAILED'), {'_http_status': 503}, {'success': True}]
        with mock.patch.object(LINUX, 'request_json', side_effect=responses) as request, \
                mock.patch.object(LINUX.time, 'sleep') as sleep:
            self.assertTrue(runner.api('/workers/subdomain')['success'])
        self.assertEqual(request.call_count, 3)
        self.assertEqual(sleep.call_args_list, [mock.call(1), mock.call(2)])
        with mock.patch.object(LINUX, 'request_json', return_value={'_http_status': 503}) as request:
            self.assertEqual(runner.api('/workers/subdomain', method='PUT')['_http_status'], 503)
        request.assert_called_once()

    def test_workers_subdomain_is_registered_for_the_authorized_account_when_missing(self):
        runner = LINUX.LinuxRunner(self.environment)
        runner.account = 'd' * 32
        calls = []
        def api(path, **kwargs):
            calls.append((path, kwargs))
            if len(calls) == 1:
                return {'success': False, '_http_status': 404, 'errors': [{'code': 10007}]}
            if len(calls) == 2:
                self.assertEqual(json.loads(runner.receipt.read_text())['state'], 'SUBDOMAIN_REGISTER_REQUESTED')
                self.assertEqual(kwargs, {'method': 'PUT', 'body': {'subdomain': 'aaris-' + 'd' * 12}})
            return {'success': True, 'result': {'subdomain': 'aaris-' + 'd' * 12}}
        runner.api = api
        runner.resolve_broker()
        self.assertEqual(len(calls), 3)
        self.assertEqual(runner.broker_url, 'https://aaris-turbo-unity-game-aris.aaris-dddddddddddd.workers.dev')

    def test_real_pipe_waits_for_complete_device_code_before_showing_link(self):
        runner = LINUX.LinuxRunner(self.environment)
        runner.tmp = self.root
        script = (
            "import sys,time;"
            "sys.stdout.write(' https://dash.cloudflare.com/oauth2/device\\n\\nand enter the code:\\n ABCD');"
            "sys.stdout.flush();time.sleep(0.1);print('-1234')"
        )
        stream = io.StringIO()
        with contextlib.redirect_stdout(stream):
            runner.run('BROWSER_LOGIN', [sys.executable, '-c', script], oauth=True)
        self.assertIn('AARIS_CF_AUTH_CODE=ABCD-1234\n', stream.getvalue())
        self.assertNotIn('AARIS_CF_AUTH_CODE=ABCD\n', stream.getvalue())

    def test_oauth_classifies_denial_and_expiry_without_retrying(self):
        for line, category in (('Error: access_denied', 'LOGIN_ACCESS_DENIED'),
                               ('Consent denied. You must grant consent to Wrangler.', 'LOGIN_ACCESS_DENIED'),
                               ('Device code expired before the request was approved.', 'LOGIN_CODE_EXPIRED'),
                               ('Error: expired_token', 'LOGIN_CODE_EXPIRED'),
                               ('self-signed certificate in certificate chain', 'LOGIN_TLS_FAILED')):
            with self.subTest(category=category):
                runner = LINUX.LinuxRunner(self.environment)
                runner.wrangler = ['mock-wrangler']
                (runner.logs / 'browser_login.log').write_text(line)
                runner.run = mock.Mock(side_effect=LINUX.RunnerError('BROWSER_LOGIN_FAILED', 1))
                with self.assertRaisesRegex(LINUX.RunnerError, category):
                    runner.login_device()
                runner.run.assert_called_once()

    def test_verified_worker_inputs_reused_across_operations(self):
        first = self.fake_linux()
        first.prepare()
        self.assertEqual(len(first.downloads), 3)
        self.assertIn('DEPLOY_PREFLIGHT', [call[0] for call in first.calls])

        self.environment['AARIS_CF_OPERATION_ID'] = 'operation_test_next'
        second = self.fake_linux()
        second.prepare()
        self.assertEqual(second.downloads, [])
        stages = [call[0] for call in second.calls]
        self.assertNotIn('DEPLOY_PREFLIGHT', stages)
        self.assertIn('DEPLOY', stages)

        cached_source = self.base / 'worker-sources' / second.source / 'worker.mjs'
        cached_source.write_text('// damaged cache')
        self.environment['AARIS_CF_OPERATION_ID'] = 'operation_test_after'
        repaired = self.fake_linux()
        repaired.prepare()
        self.assertEqual([url.rsplit('/', 1)[-1] for url in repaired.downloads],
                         ['worker.mjs', 'watch_page.mjs'])
        self.assertEqual(cached_source.read_text(), '// fixture')

    def test_successful_upload_leaves_edge_verification_to_the_phone(self):
        runner = self.fake_linux()
        runner.health_matches = mock.Mock(side_effect=AssertionError('No separate public health wait'))
        with mock.patch.object(LINUX.time, 'sleep') as sleep:
            result = runner.prepare()
        sleep.assert_not_called()
        self.assertEqual(result['state'], 'CF_DEPLOYED_DO_PROBE_PENDING')

    def test_existing_watch_key_is_preserved(self):
        runner = self.fake_linux()
        result = runner.prepare()
        self.assertFalse(result['watch_key_installed'])
        self.assertEqual(runner.deploy_keys, {'BROKER_PROBE_HASH': 'c' * 64})
        self.assertFalse(any('KEY_INSTALL' in call[0] for call in runner.calls))
        self.assertEqual(result['state'], 'CF_DEPLOYED_DO_PROBE_PENDING')
        self.assertFalse((self.base / 'current-profile.json').exists())

    def test_new_worker_gets_watch_and_probe_hashes_in_one_deployment(self):
        runner = self.fake_linux(existing_watch=False)
        result = runner.prepare()
        self.assertTrue(result['watch_key_installed'])
        self.assertEqual(runner.deploy_keys, {'BROKER_PROBE_HASH': 'c' * 64, 'WATCH_TOKEN_HASH': 'b' * 64})
        [deploy] = [call for call in runner.calls if call[0] == 'DEPLOY']
        self.assertNotIn('b' * 64, ' '.join(deploy[1]))
        self.assertNotIn('c' * 64, ' '.join(deploy[1]))
        self.assertFalse(any('KEY_INSTALL' in call[0] for call in runner.calls))

    def test_unconfirmed_secret_names_block_the_deployment(self):
        runner = self.fake_linux()
        runner.api.return_value = {'success': False, '_http_status': 403}
        with self.assertRaisesRegex(LINUX.RunnerError, 'SECRET_NAMES_VERIFY_FAILED') as raised:
            runner.prepare()
        self.assertEqual(raised.exception.http_status, 403)
        self.assertNotIn('DEPLOY', [call[0] for call in runner.calls])
        self.assertFalse(runner.receipt.exists())

    def test_unknown_deploy_does_not_retry_or_change_secrets(self):
        runner = self.fake_linux(health=False, deploy_failure=LINUX.RunnerError('NETWORK', 1))
        with mock.patch.object(LINUX.time, 'sleep'), self.assertRaises(LINUX.RunnerError) as raised:
            runner.prepare()
        self.assertEqual(raised.exception.code, 76)
        self.assertEqual(sum(c[0] == 'DEPLOY' for c in runner.calls), 1)
        self.assertFalse(any('KEY_INSTALL' in c[0] for c in runner.calls))
        phase = json.loads(runner.receipt.read_text())
        self.assertEqual(phase['state'], 'DEPLOY_REQUESTED')
        self.assertTrue(phase['secrets_with_deploy'])

    def test_resuming_unknown_deploy_checks_receipt_before_redeploy(self):
        runner = self.fake_linux(resumed=True, health=False)
        runner.phase('DEPLOY_REQUESTED', secrets_with_deploy=True)
        with mock.patch.object(LINUX.time, 'sleep'), self.assertRaises(LINUX.RunnerError) as raised:
            runner.prepare()
        self.assertEqual(raised.exception.code, 76)
        self.assertNotIn('DEPLOY', [c[0] for c in runner.calls])

    def test_confirmed_remote_deploy_resumes_without_redeploy(self):
        runner = self.fake_linux(resumed=True, health=True)
        runner.phase('DEPLOY_REQUESTED', secrets_with_deploy=True, watch_key_installed=True)
        runner.health_matches = mock.Mock(side_effect=[False, True])
        with mock.patch.object(LINUX.time, 'sleep') as sleep:
            result = runner.prepare()
        sleep.assert_called_once_with(1)
        self.assertNotIn('DEPLOY', [c[0] for c in runner.calls])
        self.assertFalse(any('KEY_INSTALL' in c[0] for c in runner.calls))
        self.assertTrue(result['watch_key_installed'])

    def test_stale_confirmed_operation_never_overwrites_changed_deployment(self):
        for phase in ('DEPLOY_CONFIRMED', 'WATCH_SECRET_REQUESTED',
                      'PROBE_SECRET_REQUESTED', 'CF_DEPLOYED_DO_PROBE_PENDING'):
            with self.subTest(phase=phase):
                runner = self.fake_linux(resumed=True, health=False)
                runner.phase(phase)
                with mock.patch.object(LINUX.time, 'sleep'), self.assertRaises(LINUX.RunnerError) as raised:
                    runner.prepare()
                self.assertEqual(raised.exception.code, 76)
                self.assertNotIn('DEPLOY', [call[0] for call in runner.calls])
                self.assertFalse(any('KEY_INSTALL' in call[0] for call in runner.calls))

    def test_resume_preserves_successful_watch_key_receipt(self):
        runner = self.fake_linux(resumed=True, health=True)
        runner.phase('PROBE_SECRET_REQUESTED', watch_key_installed=True)
        result = runner.prepare()
        self.assertTrue(result['watch_key_installed'])
        self.assertNotIn('WATCH_KEY_INSTALL', [c[0] for c in runner.calls])

    def test_ctrl_c_is_not_swallowed_by_deploy_reconciliation(self):
        runner = self.fake_linux(deploy_failure=LINUX.Interrupted('CANCELLED', 130))
        with self.assertRaises(LINUX.Interrupted) as raised:
            runner.prepare()
        self.assertEqual(raised.exception.code, 130)
        self.assertNotIn('PROBE_KEY_INSTALL', [c[0] for c in runner.calls])
        self.assertEqual(json.loads(runner.receipt.read_text())['state'], 'DEPLOY_REQUESTED')

    def test_health_requires_exact_operation_and_source(self):
        runner = self.fake_linux()
        runner.broker_url = 'https://aaris-turbo-unity-game-aris.example.workers.dev'
        original = LINUX.LinuxRunner.health_matches.__get__(runner, LINUX.LinuxRunner)
        valid = dict(service='aaris-turbo', status='ready', transaction_protocol=1,
                     deployment_operation=runner.operation, source_sha=runner.source)
        with mock.patch.object(LINUX, 'request_json', return_value=valid):
            self.assertTrue(original())
        for key in ('deployment_operation', 'source_sha', 'transaction_protocol'):
            wrong = {**valid, key: 'wrong'}
            with mock.patch.object(LINUX, 'request_json', return_value=wrong):
                self.assertFalse(original())

    def test_operation_identity_cannot_change_on_resume(self):
        LINUX.LinuxRunner(self.environment)
        changed = {**self.environment, 'AARIS_SOURCE_SHA': 'f' * 40}
        with self.assertRaises(LINUX.RunnerError):
            LINUX.LinuxRunner(changed)

    def test_hashes_are_pinned_for_both_cpu_architectures(self):
        self.assertEqual(set(LINUX.NODE_RELEASES), {'x86_64', 'aarch64'})
        self.assertEqual(LINUX.NODE_RELEASES['aarch64'][1], '1725602e9fb150eb8b8220a899085190e1c04d1a5f3862b01c3dc1dfce0157f9')
        self.assertEqual(LINUX.NODE_RELEASES['x86_64'][1], 'fb870226119d47378fa9c92c4535389c72dae14fcc7b47e6fdcc82c43de5a547')

class PrivacyTests(Fixture):
    def resumed_auth_fixture(self, first=None, second=None):
        runner = LINUX.LinuxRunner({**self.environment, 'AARIS_CF_RESUME': '1'})
        auth_path = runner.profile / '.wrangler/config/default.toml'
        auth_path.parent.mkdir(parents=True, exist_ok=True)
        auth_path.write_text('oauth_token = "PRIVATE_OLD_TEST_TOKEN"\n')
        LINUX.atomic_json(runner.op / 'account.json', {'account_id': 'd' * 32})
        calls = []

        def login():
            calls.append('LOGIN')
            auth_path.write_text('oauth_token = "PRIVATE_NEW_TEST_TOKEN"\n')

        def accounts(endpoint):
            self.assertEqual(endpoint, '/accounts?per_page=50&page=1')
            calls.append('ACCOUNTS')
            if calls.count('ACCOUNTS') == 1:
                if isinstance(first, Exception):
                    raise first
                return first or {'success': False, '_http_status': 401}
            self.assertEqual(runner.oauth_token, 'PRIVATE_NEW_TEST_TOKEN')
            return second or {'success': True, 'result': [{'id': 'd' * 32}]}

        runner.login = mock.Mock(side_effect=login)
        runner.provider_request = mock.Mock(side_effect=accounts)
        runner.run = mock.Mock(side_effect=AssertionError('Fresh account verification uses the Cloudflare API'))
        return runner, calls

    def test_resumed_logged_out_profile_reauthorizes_once(self):
        runner, calls = self.resumed_auth_fixture()
        runner.auth()
        self.assertEqual(calls, ['ACCOUNTS', 'LOGIN', 'ACCOUNTS'])
        self.assertEqual(runner.account, 'd' * 32)

    def test_valid_staged_approval_resumes_directly_from_account_api(self):
        runner, calls = self.resumed_auth_fixture(first={'success': True, 'result': [{'id': 'd' * 32}]})
        runner.auth()
        self.assertEqual(calls, ['ACCOUNTS'])
        self.assertEqual(runner.environment['CLOUDFLARE_ACCOUNT_ID'], 'd' * 32)

    def test_confirmed_refresh_rejection_reauthorizes_without_disclosing_log(self):
        runner, calls = self.resumed_auth_fixture(first={
            'success': False, '_http_status': 403, 'errors': [{'code': 10000, 'message': 'PRIVATE_PROVIDER_DETAIL'}],
        })
        output = io.StringIO()
        with contextlib.redirect_stdout(output):
            runner.auth()
        self.assertEqual(calls.count('LOGIN'), 1)
        self.assertNotIn('PRIVATE_NEW_TEST_TOKEN', output.getvalue())
        self.assertNotIn('PRIVATE_PROVIDER_DETAIL', output.getvalue())

    def test_refresh_network_failure_does_not_trigger_reauthorization(self):
        runner, calls = self.resumed_auth_fixture(first=LINUX.RunnerError('NETWORK_REQUEST_FAILED'))
        (runner.logs / 'old-identity.log').write_text('OAuth error: invalid_grant')
        with self.assertRaises(LINUX.RunnerError):
            runner.auth()
        self.assertNotIn('LOGIN', calls)

    def test_reauthorization_cannot_change_pinned_account(self):
        runner, calls = self.resumed_auth_fixture(second={'success': True, 'result': [{'id': 'e' * 32}]})
        with self.assertRaises(LINUX.RunnerError) as raised:
            runner.auth()
        self.assertEqual(raised.exception.category, 'OPERATION_ACCOUNT_CHANGED')
        self.assertEqual(calls.count('LOGIN'), 1)
        self.assertEqual(json.loads((runner.op / 'account.json').read_text())['account_id'], 'd' * 32)

    def test_reauthorization_is_not_repeated_when_new_login_stays_invalid(self):
        runner, calls = self.resumed_auth_fixture(second={'success': False, '_http_status': 401})
        with self.assertRaises(LINUX.RunnerError):
            runner.auth()
        self.assertEqual(calls.count('LOGIN'), 1)

    def test_new_switch_gets_fresh_approval_and_verifies_selected_account(self):
        runner = LINUX.LinuxRunner(self.environment)
        auth_path = runner.profile / '.wrangler/config/default.toml'
        auth_path.parent.mkdir(parents=True)
        auth_path.write_text('oauth_token = "fixture-preexisting"\n')

        def login():
            auth_path.write_text('oauth_token = "fixture-new-approval"\n')

        runner.login = mock.Mock(side_effect=login)
        runner.provider_request = mock.Mock(side_effect=[
            {'success': True, 'result': [{'id': 'd' * 32}], 'result_info': {'total_pages': 2}},
            {'success': True, 'result': [{'id': 'e' * 32}], 'result_info': {'total_pages': 2}},
        ])
        runner.account = 'e' * 32
        runner.auth()
        runner.login.assert_called_once()
        self.assertEqual(runner.oauth_token, 'fixture-new-approval')
        self.assertEqual(runner.environment['CLOUDFLARE_ACCOUNT_ID'], 'e' * 32)
        self.assertEqual(runner.provider_request.call_args_list, [
            mock.call('/accounts?per_page=50&page=1'), mock.call('/accounts?per_page=50&page=2'),
        ])

    def test_resuming_operation_cannot_change_its_authorized_account(self):
        env = {**self.environment, 'AARIS_CF_RESUME': '1', 'AARIS_CF_ACCOUNT_ID': 'd' * 32}
        runner = LINUX.LinuxRunner(env)
        auth_path = runner.profile / '.wrangler/config/default.toml'
        auth_path.parent.mkdir(parents=True)
        auth_path.write_text('oauth_token = "PRIVATE_TEST_TOKEN"\n')
        identity = {'success': True, 'result': [{'id': 'd' * 32}, {'id': 'e' * 32}]}
        runner.provider_request = mock.Mock(return_value=identity)
        runner.auth()
        other = LINUX.LinuxRunner({**env, 'AARIS_CF_ACCOUNT_ID': 'e' * 32})
        other.provider_request = mock.Mock(return_value=identity)
        with self.assertRaises(LINUX.RunnerError) as raised:
            other.auth()
        self.assertEqual(raised.exception.category, 'OPERATION_ACCOUNT_CHANGED')
        self.assertEqual(json.loads((runner.op / 'account.json').read_text())['account_id'], 'd' * 32)

    def test_unrelated_auth_environment_is_not_inherited(self):
        env = {**self.environment, 'GH_TOKEN': 'gh-secret', 'GITHUB_TOKEN': 'repo-secret',
               'UNITY_PASSWORD': 'unity-secret', 'CLOUDFLARE_API_TOKEN': 'cf-secret',
               'CF_API_KEY': 'api-secret', 'CLOUDFLARE_API_BASE_URL': 'https://untrusted.invalid',
               'NODE_OPTIONS': '--require=bad.js'}
        runner = LINUX.LinuxRunner(env)
        for key in ('GH_TOKEN', 'GITHUB_TOKEN', 'UNITY_PASSWORD', 'CLOUDFLARE_API_TOKEN',
                    'CF_API_KEY', 'CLOUDFLARE_API_BASE_URL', 'NODE_OPTIONS'):
            self.assertNotIn(key, runner.environment)
        self.assertEqual(runner.environment['XDG_CONFIG_HOME'], str(runner.profile))

    def test_legacy_profile_is_never_logged_out_or_overwritten(self):
        legacy = self.home / '.wrangler'
        legacy.mkdir()
        saved = legacy / 'auth'
        saved.write_text('old-current-auth')
        with self.assertRaises(LINUX.RunnerError) as raised:
            LINUX.LinuxRunner(self.environment)
        self.assertIn('LEGACY_WRANGLER', raised.exception.category)
        self.assertEqual(saved.read_text(), 'old-current-auth')

    def test_raw_tool_output_is_private(self):
        runner = LINUX.LinuxRunner(self.environment)
        runner.tmp = self.root
        stream = io.StringIO()
        with contextlib.redirect_stdout(stream):
            raw = runner.run('PROBE', [sys.executable, '-c', "print('oauth_token=SECRET_SENTINEL')"])
        self.assertIn('SECRET_SENTINEL', raw)
        self.assertNotIn('SECRET_SENTINEL', stream.getvalue())
        self.assertEqual((runner.logs / 'probe.log').stat().st_mode & 0o777, 0o600)

    def test_phone_filters_raw_output_and_provider_credentials(self):
        runner = self.phone()
        stream = io.StringIO()
        command = [sys.executable, '-c',
                   'import os; print("SECRET_SENTINEL"); '
                   'print("AARIS_CF_NODE_VERIFY_PASSED"); '
                   'print("LEAK=" + str(os.environ.get("GH_TOKEN"))); '
                   'print("CF=" + str(os.environ.get("CLOUDFLARE_API_TOKEN")))']
        with mock.patch.dict(os.environ, {'GH_TOKEN': 'GH_SECRET', 'CLOUDFLARE_API_TOKEN': 'CF_SECRET'}):
            with contextlib.redirect_stdout(stream):
                raw = runner.command('TEST', command, guest_events=True)
        self.assertIn('LEAK=None', raw)
        self.assertIn('CF=None', raw)
        self.assertNotIn('SECRET_SENTINEL', stream.getvalue())
        self.assertIn('AARIS_CF_NODE_VERIFY_PASSED', stream.getvalue())

    def test_auth_url_only_allows_official_https_device_flow(self):
        good = 'https://dash.cloudflare.com/oauth2/device?user_code=AbCd1234'
        self.assertEqual(PHONE.safe_auth_url(good), good)
        for bad in ('http://dash.cloudflare.com/oauth2/device?user_code=AbCd1234',
                    'https://dash.cloudflare.com.evil.invalid/oauth2/device?user_code=AbCd1234',
                    'https://user@dash.cloudflare.com/oauth2/device?user_code=AbCd1234',
                    'https://dash.cloudflare.com:444/oauth2/device?user_code=AbCd1234',
                    'https://dash.cloudflare.com/oauth2/device?user_code=x%0Asecret'):
            self.assertIsNone(PHONE.safe_auth_url(bad))
        self.assertEqual(LINUX.device_authorization('\x1b[31m' + good + '\x1b[0m')[1], 'AbCd1234')

    def test_browser_approval_requires_first_party_pkce_and_registered_loopback(self):
        good = callback_link()
        self.assertEqual(PHONE.safe_auth_url(good), good)
        for url in (callback_link(redirect_uri='https://example.invalid/oauth/callback'),
                    callback_link(redirect_uri='http://localhost:8160/oauth/callback'),
                    callback_link(code_challenge_method='plain'), callback_link(client_id='unknown'),
                    good + '&state=duplicated', good.replace('dash.cloudflare.com', 'dash.cloudflare.com.example.com')):
            self.assertIsNone(PHONE.safe_auth_url(url))

    def test_receipt_rejects_symlink_target(self):
        target = self.root / 'real'
        target.write_text('preserve')
        link = self.root / 'link'
        link.symlink_to(target)
        with self.assertRaises(LINUX.RunnerError):
            LINUX.atomic_json(link, {'state': 'new'})
        self.assertEqual(target.read_text(), 'preserve')

    def test_auth_token_cannot_be_sent_to_arbitrary_host(self):
        with self.assertRaises(LINUX.RunnerError):
            LINUX.request_json('https://evil.invalid/a', token='SECRET')

class PhoneFlowTests(Fixture):
    def test_both_proot_generations_have_explicit_owned_guest_name(self):
        self.assertEqual(PHONE.guest_install_command('--name NAME'), ['proot-distro', 'install', 'ubuntu:24.04', '--name', 'aaris-cf-1476186335'])
        self.assertEqual(PHONE.guest_install_command('--override-alias alias'), ['proot-distro', 'install', '--override-alias', 'aaris-cf-1476186335', 'ubuntu'])

    def test_owned_guest_shell_failure_recovers_once_and_reuses_prepared_guest(self):
        runner = self.phone()
        prefix = self.root / 'termux'
        containers = prefix / 'var/lib/proot-distro/containers'
        old_root = containers / PHONE.GUEST / 'rootfs'
        old_root.mkdir(parents=True)
        preserved = old_root / 'existing-data'
        preserved.write_text('preserve')
        PHONE.atomic_json(self.base / 'guest-owner.json', {'owner': 'aaris-cf-runner', 'guest': PHONE.GUEST})
        commands = []

        def command(stage, argv, **kwargs):
            commands.append((stage, argv))
            if stage == 'RUNNER_CAPABILITIES':
                return '--name NAME'
            if stage == 'LINUX_RUNNER_INSTALL':
                (containers / argv[-1] / 'rootfs').mkdir(parents=True)
            if stage == 'LINUX_PACKAGES' and argv[2] == PHONE.GUEST:
                raise PHONE.RunnerError('LINUX_GUEST_SHELL_UNAVAILABLE')
            return ''

        with mock.patch.dict(os.environ, {'PREFIX': str(prefix)}), \
                mock.patch.object(PHONE.shutil, 'which', return_value='/mock/bin'):
            runner.command = command
            runner.ensure_guest()
            self.assertEqual(runner.guest, PHONE.RECOVERY_GUEST)
            self.assertEqual([stage for stage, _ in commands].count('LINUX_RUNNER_INSTALL'), 1)
            self.assertEqual(preserved.read_text(), 'preserve')
            warm = self.phone()
            warm.command = mock.Mock()
            warm.ensure_guest()
            warm.command.assert_not_called()
            self.assertEqual(warm.guest, PHONE.RECOVERY_GUEST)

    def test_interrupted_dpkg_is_configured_in_the_owned_guest_then_retried(self):
        runner = self.phone()
        prefix = self.root / 'termux'
        (prefix / 'var/lib/proot-distro/containers' / PHONE.GUEST / 'rootfs').mkdir(parents=True)
        PHONE.atomic_json(self.base / 'guest-owner.json', {'owner': 'aaris-cf-runner', 'guest': PHONE.GUEST})
        runner.command = mock.Mock(side_effect=[PHONE.RunnerError('LINUX_PACKAGE_DPKG_INTERRUPTED'), '', ''])
        with mock.patch.dict(os.environ, {'PREFIX': str(prefix)}), \
                mock.patch.object(PHONE.shutil, 'which', return_value='/mock/bin'):
            runner.ensure_guest()
        self.assertEqual([call.args[0] for call in runner.command.call_args_list],
                         ['LINUX_PACKAGES', 'LINUX_PACKAGES_RECOVER', 'LINUX_PACKAGES'])
        self.assertEqual(runner.command.call_args_list[1].args[1][-3:], ['/usr/bin/dpkg', '--configure', '-a'])
        self.assertTrue((self.base / 'guest-ready.json').is_file())

    def test_worker_prepare_has_no_codespace_dependency(self):
        runner = self.phone()
        runner.ensure_guest = lambda: None
        runner.copy_source = lambda: None
        calls = []
        def command(stage, argv, **kwargs):
            calls.append(argv)
            PHONE.atomic_json(runner.op / 'result.json', {
                'operation_id': runner.args.operation, 'source_sha': runner.args.source_sha,
                'state': 'CF_DEPLOYED_DO_PROBE_PENDING', 'account_id': 'd' * 32,
                'broker_url': 'https://aaris-turbo-unity-game-aris.example.workers.dev',
                'watch_key_installed': False,
            })
        runner.command = command
        runner.prepare()
        self.assertEqual(calls[0][0], 'proot-distro')
        self.assertNotIn('gh', calls[0])
        self.assertNotIn('codespace', ' '.join(calls[0]).lower())
        self.assertTrue(Path(runner.args.output).is_file())

    def test_abort_keeps_profile_and_unknown_remote_receipt(self):
        runner = self.phone()
        profile = runner.op / 'profile'
        profile.mkdir()
        (profile / 'credential').write_text('PRIVATE')
        PHONE.atomic_json(runner.op / 'phase.json', {'state': 'DEPLOY_REQUESTED'})
        PHONE.atomic_json(runner.base / 'current-profile.json', {'operation_id': 'old-operation'})
        with self.assertRaises(PHONE.RunnerError) as raised:
            runner.abort()
        self.assertEqual(raised.exception.code, 76)
        self.assertEqual((profile / 'credential').read_text(), 'PRIVATE')
        self.assertEqual(json.loads((runner.op / 'phase.json').read_text())['state'], 'DEPLOY_REQUESTED')
        self.assertEqual(json.loads((runner.base / 'current-profile.json').read_text())['operation_id'], 'old-operation')

    def test_commit_changes_pointer_only_after_receipt(self):
        runner = self.phone()
        with self.assertRaises(PHONE.RunnerError):
            runner.commit()
        PHONE.atomic_json(runner.op / 'result.json', {
            'operation_id': runner.args.operation, 'source_sha': runner.args.source_sha,
            'state': 'CF_DEPLOYED_DO_PROBE_PENDING', 'account_id': 'd' * 32,
            'broker_url': 'https://aaris-turbo-unity-game-aris.example.workers.dev',
        })
        runner.commit()
        self.assertEqual(json.loads((runner.base / 'current-profile.json').read_text())['operation_id'], runner.args.operation)

    def test_second_runner_is_busy_without_cleanup(self):
        runner = self.phone(mode='abort')
        fd = os.open(runner.base / 'phone-runner.lock', os.O_RDWR | os.O_CREAT, 0o600)
        try:
            fcntl.flock(fd, fcntl.LOCK_EX | fcntl.LOCK_NB)
            with self.assertRaises(PHONE.RunnerError) as raised:
                runner.execute()
            self.assertEqual(raised.exception.code, 75)
            self.assertFalse((runner.op / 'abort.json').exists())
        finally:
            os.close(fd)

    def test_signal_exit_code_is_preserved(self):
        runner = self.phone()
        with self.assertRaises(PHONE.RunnerError) as raised:
            runner.command('CANCEL_TEST', [sys.executable, '-c', 'raise SystemExit(130)'])
        self.assertEqual(raised.exception.code, 130)

class RepositoryIsolationTests(Fixture):
    def test_defaults_isolate_both_runners_from_existing_repository_state(self):
        previous = self.home / '.local/share/aaris-cf-runner'
        (previous / 'operations/previous-operation/profile').mkdir(parents=True)
        saved = previous / 'operations/previous-operation/profile/credential'
        saved.write_bytes(b'previous-private-profile')
        selected = previous / 'current-profile.json'
        selected.write_bytes(b'{"operation_id":"previous-operation"}\n')
        old_bytes = {path: path.read_bytes() for path in (saved, selected)}
        environment = {key: value for key, value in self.environment.items()
                       if key != 'AARIS_CF_RUNNER_STATE'}
        with mock.patch.dict(os.environ, {}, clear=True):
            phone = PHONE.PhoneRunner(argparse.Namespace(operation='operation_test_0123'), ROOT / 'Tools/Codespaces')
        linux = LINUX.LinuxRunner(environment)
        expected = previous / 'repos/1476186335'
        self.assertEqual(phone.base, expected)
        self.assertEqual(linux.base, expected)
        self.assertTrue(linux.profile.is_relative_to(expected))
        self.assertFalse((expected / 'current-profile.json').exists())
        for path, value in old_bytes.items():
            self.assertEqual(path.read_bytes(), value)

    def test_stale_explicit_state_override_is_rejected_without_adopting_profile(self):
        self.base.mkdir()
        selected = self.base / 'current-profile.json'
        selected.write_bytes(b'{"operation_id":"old-repository"}\n')
        for module, create in ((PHONE, self.phone), (LINUX, lambda: LINUX.LinuxRunner(self.environment))):
            with self.subTest(module=module.__name__):
                with self.assertRaises(module.RunnerError) as raised:
                    create()
                self.assertEqual(raised.exception.category, 'RUNNER_REPOSITORY_UNBOUND')
                self.assertEqual(selected.read_bytes(), b'{"operation_id":"old-repository"}\n')
                self.assertFalse((self.base / 'repository.json').exists())
                self.assertFalse((self.base / 'operations').exists())

    def test_state_bound_to_another_repository_is_not_rebound(self):
        self.base.mkdir()
        receipt = self.base / 'repository.json'
        previous = {'repository': 'sundamunda289-art/Unity-Game-Aris',
                    'repository_id': '1443109769', 'worker_name': 'aaris-turbo-terminal'}
        receipt.write_text(json.dumps(previous))
        for module, create in ((PHONE, self.phone), (LINUX, lambda: LINUX.LinuxRunner(self.environment))):
            with self.subTest(module=module.__name__):
                with self.assertRaises(module.RunnerError) as raised:
                    create()
                self.assertEqual(raised.exception.category, 'RUNNER_REPOSITORY_MISMATCH')
                self.assertEqual(json.loads(receipt.read_text()), previous)
                self.assertFalse((self.base / 'operations').exists())

    def test_phone_and_linux_share_one_private_repository_receipt(self):
        phone = self.phone()
        linux = LINUX.LinuxRunner(self.environment)
        self.assertEqual(phone.op, linux.op)
        receipt = self.base / 'repository.json'
        self.assertEqual(json.loads(receipt.read_text()), {
            'repository': 'sundamunda299-rok/Unity-Game-Aris', 'repository_id': '1476186335',
            'worker_name': 'aaris-turbo-unity-game-aris',
        })
        self.assertEqual(receipt.stat().st_mode & 0o777, 0o600)
        self.phone(resume=True)
        LINUX.LinuxRunner({**self.environment, 'AARIS_CF_RESUME': '1'})

    def test_repository_receipt_symlink_is_rejected_without_touching_target(self):
        self.base.mkdir()
        target = self.root / 'other-repository.json'
        target.write_text('preserve')
        (self.base / 'repository.json').symlink_to(target)
        for module, create in ((PHONE, self.phone), (LINUX, lambda: LINUX.LinuxRunner(self.environment))):
            with self.subTest(module=module.__name__):
                with self.assertRaises(module.RunnerError):
                    create()
                self.assertEqual(target.read_text(), 'preserve')

    def test_existing_old_guest_is_preserved_while_new_guest_is_installed(self):
        runner = self.phone()
        prefix = self.root / 'termux'
        old_guest = prefix / 'var/lib/proot-distro/installed-rootfs/aaris-cf-runner'
        old_guest.mkdir(parents=True)
        saved = old_guest / 'private-profile'
        saved.write_bytes(b'old-repository-guest')
        calls = []
        def command(stage, argv, **kwargs):
            calls.append((stage, argv))
            return '--name NAME' if stage == 'RUNNER_CAPABILITIES' else ''
        runner.command = command
        with mock.patch.dict(os.environ, {'PREFIX': str(prefix)}), \
                mock.patch.object(PHONE.shutil, 'which', side_effect=lambda name: '/mock/' + name), \
                mock.patch.object(PHONE.os, 'uname', return_value=types.SimpleNamespace(machine='aarch64')):
            runner.ensure_guest()
        self.assertIn(('LINUX_RUNNER_INSTALL', ['proot-distro', 'install', 'ubuntu:24.04', '--name', 'aaris-cf-1476186335']), calls)
        for _, argv in calls:
            if argv[:2] == ['proot-distro', 'login']:
                self.assertEqual(argv[2], 'aaris-cf-1476186335')
                self.assertIn(str(self.base) + ':/aaris-cf-state', argv)
            self.assertNotIn('uninstall', argv)
            self.assertNotIn('reset', argv)
            self.assertNotIn('aaris-cf-runner', argv)
        self.assertEqual(saved.read_bytes(), b'old-repository-guest')

    def test_worker_downloads_use_only_pinned_migrated_canonical_repository(self):
        runner = self.fake_linux()
        runner.prepare()
        prefix = 'https://raw.githubusercontent.com/sundamunda299-rok/Unity-Game-Aris/' + 'a' * 40 + '/Tools/Turbo/'
        self.assertEqual(runner.downloads, [prefix + name for name in ('wrangler.jsonc', 'worker.mjs', 'watch_page.mjs')])

    def test_old_worker_configuration_is_rejected_before_authorization(self):
        runner = self.fake_linux()
        auth = mock.Mock()
        runner.auth = auth
        original_download = runner.download
        def stale_download(url, target, expected=None):
            original_download(url, target, expected)
            if target.name == 'wrangler.jsonc':
                target.write_text(json.dumps({'name': 'aaris-turbo-terminal', 'main': './worker.mjs'}))
        runner.download = stale_download
        with self.assertRaises(LINUX.RunnerError) as raised:
            runner.prepare()
        self.assertEqual(raised.exception.category, 'CANONICAL_WORKER_CONFIG_MISMATCH')
        auth.assert_not_called()
        self.assertEqual(runner.calls, [])

class ProcessCleanupTests(Fixture):
    def test_exited_group_leader_does_not_hide_live_descendant(self):
        for module, kind in ((LINUX, 'linux'), (PHONE, 'phone')):
            with self.subTest(runner=kind):
                runner = LINUX.LinuxRunner(self.environment) if kind == 'linux' else self.phone()
                runner.tmp = self.root
                pidfile = self.root / (kind + '-exited-leader.json')
                previous_handler = signal.getsignal(signal.SIGTERM)
                unrelated = subprocess.Popen([sys.executable, '-c', 'import time;time.sleep(30)'])
                def interrupt(signum, frame):
                    raise module.Interrupted('TERMINATED', 143)
                signal.signal(signal.SIGTERM, interrupt)
                def send_signal():
                    for _ in range(150):
                        try:
                            ids = json.loads(pidfile.read_text())
                            fields = (Path('/proc') / str(ids['leader']) / 'stat').read_text().rsplit(')', 1)[1].split()
                            if fields[0] == 'Z':
                                os.kill(os.getpid(), signal.SIGTERM)
                                return
                        except (OSError, ValueError):
                            pass
                        time.sleep(0.02)
                timer = threading.Thread(target=send_signal, daemon=True)
                timer.start()
                code = ('import json,os,pathlib,subprocess,sys; '
                        'p=subprocess.Popen([sys.executable,"-c","import time;time.sleep(30)"]); '
                        'pathlib.Path(sys.argv[1]).write_text(json.dumps({"leader":os.getpid(),"child":p.pid})); '
                        'os._exit(0)')
                try:
                    command = runner.run if kind == 'linux' else runner.command
                    with self.assertRaises(module.Interrupted):
                        command('EXITED_LEADER', [sys.executable, '-c', code, str(pidfile)])
                    self.assertIsNone(unrelated.poll())
                    ids = json.loads(pidfile.read_text())
                    status = Path('/proc') / str(ids['child']) / 'stat'
                    self.assertTrue(not status.exists() or status.read_text().rsplit(')', 1)[1].split()[0] == 'Z')
                finally:
                    signal.signal(signal.SIGTERM, previous_handler)
                    timer.join(timeout=4)
                    runner.stop_child()
                    unrelated.terminate()
                    unrelated.wait(timeout=5)
                    if pidfile.is_file():
                        try:
                            os.kill(json.loads(pidfile.read_text())['child'], signal.SIGTERM)
                        except ProcessLookupError:
                            pass

    def test_interruption_stops_only_owned_process_group(self):
        runner = LINUX.LinuxRunner(self.environment)
        runner.tmp = self.root
        pidfile = self.root / 'owned-child.pid'
        unrelated = subprocess.Popen([sys.executable, '-c', 'import time;time.sleep(30)'])
        old_handler = signal.getsignal(signal.SIGTERM)
        def interrupt(signum, frame):
            raise LINUX.Interrupted('TERMINATED', 143)
        signal.signal(signal.SIGTERM, interrupt)
        def send_signal():
            for _ in range(100):
                if pidfile.exists():
                    os.kill(os.getpid(), signal.SIGTERM)
                    return
                time.sleep(0.02)
        timer = threading.Thread(target=send_signal, daemon=True)
        timer.start()
        child_code = (
            'import subprocess,sys,time,pathlib; '
            'p=subprocess.Popen([sys.executable,"-c","import time;time.sleep(30)"]); '
            'pathlib.Path(sys.argv[1]).write_text(str(p.pid)); time.sleep(30)'
        )
        try:
            with self.assertRaises(LINUX.Interrupted):
                runner.run('CLEANUP_FIXTURE', [sys.executable, '-c', child_code, str(pidfile)])
            self.assertIsNone(unrelated.poll())
            self.assertIsNotNone(runner.child.poll())
            child_pid = int(pidfile.read_text())
            status = Path('/proc') / str(child_pid) / 'stat'
            self.assertTrue(not status.exists() or status.read_text().split()[2] == 'Z')
        finally:
            signal.signal(signal.SIGTERM, old_handler)
            timer.join(timeout=3)
            runner.stop_child()
            unrelated.terminate()
            unrelated.wait(timeout=5)

if __name__ == '__main__':
    unittest.main()
