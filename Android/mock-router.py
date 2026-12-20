"""Fictional ARRIS HTTPS server with one constrained web-flag test, solely for CI."""
import base64
import json
import ssl
import threading
from http.server import BaseHTTPRequestHandler, ThreadingHTTPServer


class RouterFixture:
    def __init__(self, certificate, private_key):
        self.webui = "0"
        self.lookup_source = "https://plt.surfboardconnect.com/manifest"
        self.lookup_writes = 0
        self.webui_writes = 0
        self.logins = 0
        self.woba_logins = 0
        self.woba_writes = 0
        self.completion_writes = 0
        self.onboarding = '1'
        self.ble_service = '1'
        self.woba_cookie = ''
        self.cookie = ''
        self.anonymous_reads = 0
        self.protected_reads = 0
        owner = self

        class Handler(BaseHTTPRequestHandler):
            protocol_version = 'HTTP/1.1'

            def log_message(self, *_args):
                pass

            def reply(self, payload, cookie=None):
                body = json.dumps({'RESPONSE': payload}).encode()
                self.send_response(200)
                self.send_header('Content-Type', 'application/json')
                self.send_header('Content-Length', str(len(body)))
                self.send_header('Connection', 'close')
                if cookie or payload['STATUS'] == 'Login-OK':
                    self.send_header('Set-Cookie', (cookie or owner.cookie) + '; Path=/; HttpOnly; Secure')
                self.end_headers()
                self.wfile.write(body)

            def do_POST(self):
                # Only login and the exact reviewed web-interface test are accepted.
                if self.path not in ('/loginAction', '/setData', '/woba_loginAction', '/woba_setData'):
                    raise AssertionError('Unexpected modifying request')
                if 'chunked' in self.headers.get('Transfer-Encoding', '').lower():
                    chunks = []
                    while True:
                        size = int(self.rfile.readline().split(b';', 1)[0], 16)
                        if size == 0:
                            while self.rfile.readline().strip():
                                pass
                            break
                        chunks.append(self.rfile.read(size))
                        self.rfile.read(2)
                    body = b''.join(chunks)
                else:
                    body = self.rfile.read(int(self.headers.get('Content-Length', 0)))
                if self.path == '/woba_loginAction':
                    if owner.onboarding == '0':
                        self.reply({'STATUS': 'LoginNotApplicable'})
                        return
                    expected = base64.b64encode(b'maxadmin:maxpassword')
                    if not body.startswith(b'arg=' + expected + b'&'):
                        self.reply({'STATUS': 'IncorrectCredentials'})
                        return
                    owner.woba_logins += 1
                    owner.woba_cookie = 'MOBAPPSESSID=fictional-woba-' + str(owner.woba_logins)
                    self.reply({'STATUS': 'OK', 'OBASTATUS': owner.onboarding, 'BLESTATUS': owner.ble_service}, owner.woba_cookie)
                    return
                if self.path == '/woba_setData':
                    if self.headers.get('Cookie') != owner.woba_cookie or not owner.woba_cookie:
                        self.reply({'STATUS': 'SessionTimeout'})
                        return
                    expected = {'REQUEST': {'OPERTYPE': 'MODIFY', 'OB_LCAINFO': {'LCA_USERNAME': 'wobaadmin', 'LCA_PASSWORD': 'FictionalWOBAAdminPassword123!'}}}
                    if json.loads(body) != expected or owner.woba_writes:
                        raise AssertionError('Unexpected or repeated WOBA credential request')
                    owner.woba_writes += 1
                    self.reply({'STATUS': 'SUCCESS'})
                    return
                if self.path == '/setData':
                    if self.headers.get('Cookie') != owner.cookie or not owner.cookie:
                        self.reply({'STATUS': 'SessionTimeout'})
                        return
                    request = json.loads(body)
                    if 'TURNOFFBLE' in request.get('REQUEST', {}):
                        if request != {'REQUEST': {'OPERTYPE': 'MODIFY', 'TURNOFFBLE': '1'}} or owner.completion_writes or owner.ble_service != '1':
                            raise AssertionError('Unexpected, unavailable or repeated completion request')
                        owner.completion_writes += 1
                        owner.onboarding = '0'
                        owner.ble_service = '0'
                        self.reply({'STATUS': 'SUCCESS'})
                        return
                    if 'UPDATE' in request.get('REQUEST', {}):
                        address = ('http://10.0.2.15:8765/arris-lookup/0123456789abcdef0123456789abcdef/manifest'
                                   if owner.lookup_writes == 0 else 'https://plt.surfboardconnect.com/manifest')
                        expected = {'REQUEST': {'OPERTYPE': 'MODIFY', 'UPDATE': {'CONTAINER': 'Update', 'URL': address}}}
                        if request != expected or owner.lookup_writes >= 2:
                            raise AssertionError('Unexpected firmware action or lookup payload')
                        owner.lookup_writes += 1
                        owner.lookup_source = address
                        self.reply({'STATUS': 'OK'})
                        return
                    expected = {'REQUEST': {'OPERTYPE': 'MODIFY', 'LOGINCFG': {'WEBUIENABLE': '1' if owner.webui == '0' else '0'}}}
                    if request != expected:
                        raise AssertionError('Unexpected web-interface payload')
                    owner.webui = request['REQUEST']['LOGINCFG']['WEBUIENABLE']
                    owner.webui_writes += 1
                    self.reply({'STATUS': 'OK'})
                    return
                expected = base64.b64encode(b'test%40example.com:FictionalLocalPassword123!')
                if not body.startswith(b'arg=' + expected + b'&') and not (owner.woba_writes == 1 and body.startswith(b'arg=' + base64.b64encode(b'wobaadmin:FictionalWOBAAdminPassword123!') + b'&')):
                    self.reply({'STATUS': 'IncorrectCredentials'})
                    return
                owner.logins += 1
                owner.cookie = 'MOBAPPSESSID=fictional-session-' + str(owner.logins)
                self.reply({'STATUS': 'Login-OK', 'OBASTATUS': owner.onboarding, 'BLESTATUS': owner.ble_service})

            def do_GET(self):
                if self.path.startswith('/woba_getData?key='):
                    if self.headers.get('Cookie') != owner.woba_cookie or not owner.woba_cookie:
                        self.reply({'STATUS': 'SessionTimeout'})
                        return
                    key = self.path.split('=', 1)[1]
                    values = {
                        'OB_DEVICEINFO_ALL': {'OB_DEVICEINFO': {'MAX_SERIAL_NO': 'TESTSERIAL123', 'MAX_WAN_MAC': '001122334455', 'MAX_MODEL_NO': 'WR11AXER1', 'DUID': 'MUST_NOT_RETAIN'}},
                        'OB_DEVICEMODE_ALL': {'OB_DEVICEMODE': {'DEVICE_MODE': 'MAINAP'}},
                        'OB_CAPABILITIES_ALL': {'CAPABILITIES': [{'MODEL': 'W30', 'FW_VERSION': 'AXR.0814.240522.10'}]},
                        'OB_SWUPDATESTATUS_ALL': {'OB_SWUPDATESTATUS': {'UPGRADE_STATUS': 'LatestSoftwareInstalled', 'PROGRESS_PERCENTAGE': '0'}},
                        'OB_WANSTATUS_ALL': {'OB_WANSTATUS': {'WAN_STATUS': 'Down'}},
                        'OB_DEVICESTATUS_ALL': {'OB_DEVICESTATUS': {'MAINAP_STATE': 'Waiting', 'NUM_SATELLITES': '0'}},
                        'OB_POSTRESET_SETTINGS_ALL': {'OB_POSTRESET_SETTINGS': {}},
                        'OB_PHYACCSSHASH_ALL': {'OB_PHYACCSSHASH': {'PHYSICAL_ACCESS_HASH': 'FICTIONALHASH0001'}}
                    }
                    self.reply({'STATUS': 'OK', **values[key]})
                    return
                if self.headers.get('Cookie') != owner.cookie or not owner.cookie:
                    owner.anonymous_reads += 1
                    self.reply({'STATUS': 'SessionTimeout'})
                    return
                owner.protected_reads += 1
                if self.path == '/getData?key=DEVICE_INFO_ALL':
                    self.reply({'STATUS': 'OK', 'DEVICE_INFO': {'SERIAL_KEY': 'TESTSERIAL123', 'MODEL_NAME': 'W30', 'HARDWARE_VERSION': 'WR11AXER1', 'SOFTWARE_VERSION': 'AXR.0814.240522.10'}})
                elif self.path == '/getData?key=LOGINCFG_ALL':
                    self.reply({'STATUS': 'OK', 'LOGINCFG': {'WEBUIENABLE': owner.webui, 'SSOPASSWORD': 'FictionalSecret'}})
                elif self.path == '/getData?key=DEVICESTATUS_ALL':
                    self.reply({'STATUS': 'OK', 'DEVICESTATUS': {'BOOTING': '0', 'SOFTWAREUPDATEACTIVE': '0'}})
                elif self.path == '/getData?key=FIRMWARE_ALL':
                    self.reply({'STATUS': 'OK', 'FIRMWARE': {'UPGRADE_SW': '0'}})
                elif self.path == '/getData?key=UPDATE_ALL':
                    self.reply({'STATUS': 'OK', 'UPDATE': {'URL': owner.lookup_source, 'STATUS': 'Unknown', 'PERCENTAGE': '0',
                                                        'CURRENT_VERSION': 'AXR.0814.240522.10', 'UPGRADE_VERSION': 'AXR.0814.240522.10'}})
                elif self.path == '/getData?key=DEVICEOPERMODE_ALL':
                    self.reply({'STATUS': 'OK', 'DEVICEOPERMODE': {'MODE': 'BRIDGE'}})
                else:
                    raise AssertionError('Unexpected read')

        self.server = ThreadingHTTPServer(('0.0.0.0', 50011), Handler)
        context = ssl.SSLContext(ssl.PROTOCOL_TLS_SERVER)
        context.load_cert_chain(certificate, private_key)
        self.server.socket = context.wrap_socket(self.server.socket, server_side=True)
        threading.Thread(target=self.server.serve_forever, daemon=True).start()
