// k6 load test for PMHS 2.0: telematics ingestion (REST batches), officer reads and public journey planner.
//
//   k6 run tests/beban/pmhs.js                                    # defaults: local dev stack
//   k6 run -e API=https://api.pmhs.example -e KENDERAAN=2000 -e MINIT=15 tests/beban/pmhs.js
//
// Targets (thresholds) are starting points, not agreed SLAs: set them with APAD (proposal: 99.5 % uptime,
// tens of thousands of vehicles). Run against a staging copy, never production: setup() creates a test company
// "BEBAN-K6" and vehicles BEBANxxxxx.
import http from 'k6/http';
import { check, sleep } from 'k6';
import { Counter } from 'k6/metrics';

const API = __ENV.API || 'http://localhost:5100';
const KC = __ENV.KC || 'http://localhost:8080/realms/pmhs';
const KENDERAAN = parseInt(__ENV.KENDERAAN || '500');   // simulated vehicles
const SELANG = parseInt(__ENV.SELANG_SAAT || '10');     // each vehicle reports every N seconds
const SAIZ_KUMPULAN = parseInt(__ENV.KUMPULAN || '50'); // fixes per REST batch
const MINIT = parseInt(__ENV.MINIT || '5');
const SYARIKAT = 'BEBAN-K6';

const pendua = new Counter('pmhs_kedudukan_pendua');
const dihadkan = new Counter('pmhs_awam_dihadkan');

// One "ingest" iteration sends one batch; the rate makes every vehicle report every SELANG seconds.
const kadarKumpulan = Math.max(1, Math.ceil(KENDERAAN / SAIZ_KUMPULAN / SELANG));

export const options = {
  scenarios: {
    pengambilan: { executor: 'constant-arrival-rate', exec: 'pengambilan', rate: kadarKumpulan, timeUnit: '1s',
      duration: `${MINIT}m`, preAllocatedVUs: 20, maxVUs: 200 },
    pegawai: { executor: 'constant-vus', exec: 'pegawai', vus: parseInt(__ENV.PEGAWAI || '20'), duration: `${MINIT}m` },
    awam: { executor: 'constant-vus', exec: 'awam', vus: parseInt(__ENV.AWAM || '20'), duration: `${MINIT}m` },
  },
  thresholds: {
    'http_req_failed{senario:pengambilan}': ['rate<0.01'],
    'http_req_duration{senario:pengambilan}': ['p(95)<500'],
    'http_req_failed{senario:pegawai}': ['rate<0.01'],
    'http_req_duration{senario:pegawai}': ['p(95)<1000'],
    'http_req_duration{senario:awam}': ['p(95)<1500'],
  },
};

function token(klien, rahsia) {
  const r = http.post(`${KC}/protocol/openid-connect/token`,
    { grant_type: 'client_credentials', client_id: klien, client_secret: rahsia });
  if (r.status !== 200) throw new Error(`token ${klien}: ${r.status}`);
  return r.json('access_token');
}

const noKenderaan = (i) => `BEBAN${String(i).padStart(5, '0')}`;

export function setup() {
  const admin = { headers: { Authorization: `Bearer ${token(__ENV.KLIEN_PENTADBIR || 'pmhs-pentadbir-ujian', __ENV.RAHSIA_PENTADBIR || 'pmhs-pentadbir-dev-secret')}`, 'Content-Type': 'application/json' } };
  http.post(`${API}/api/pentadbiran/syarikat`, JSON.stringify({ id: SYARIKAT, nama: 'Syarikat ujian beban (k6)' }), admin);
  for (let i = 0; i < KENDERAAN; i++) {
    const r = http.post(`${API}/api/pentadbiran/kenderaan`,
      JSON.stringify({ noPendaftaran: noKenderaan(i), syarikatId: SYARIKAT, modKod: 'BAS_EKSPRES' }), admin);
    if (r.status !== 201 && r.status !== 409) throw new Error(`kenderaan ${noKenderaan(i)}: ${r.status} ${r.body}`);
  }
  return {
    telematik: token(__ENV.KLIEN_TELEMATIK || 'pmhs-telematik-ujian', __ENV.RAHSIA_TELEMATIK || 'pmhs-telematik-dev-secret'),
    pegawai: token(__ENV.KLIEN_PEMANTAU || 'pmhs-pemantau-ujian', __ENV.RAHSIA_PEMANTAU || 'pmhs-pemantau-dev-secret'),
  };
}

// Tokens last a few minutes in the dev realm; refresh per VU when older than 4 minutes.
let tokenSendiri = null;
let tokenMasa = 0;
function tokenSegar(asal, klien, rahsia) {
  if (Date.now() - tokenMasa > 4 * 60 * 1000) {
    tokenSendiri = tokenMasa === 0 ? asal : token(klien, rahsia);
    tokenMasa = Date.now();
  }
  return tokenSendiri;
}

export function pengambilan(data) {
  const t = tokenSegar(data.telematik, __ENV.KLIEN_TELEMATIK || 'pmhs-telematik-ujian', __ENV.RAHSIA_TELEMATIK || 'pmhs-telematik-dev-secret');
  const kini = new Date();
  const kumpulan = [];
  for (let n = 0; n < SAIZ_KUMPULAN; n++) {
    const i = Math.floor(Math.random() * KENDERAAN);
    kumpulan.push({
      masa: new Date(kini.getTime() - n).toISOString(),
      noPendaftaran: noKenderaan(i), syarikatId: SYARIKAT,
      latitud: 3.0 + Math.random() * 0.3, longitud: 101.5 + Math.random() * 0.3,
      kelajuanKmj: Math.random() * 90, arahDarjah: Math.random() * 360, statusEnjin: 'ON',
    });
  }
  const r = http.post(`${API}/api/telematik/kedudukan`, JSON.stringify(kumpulan),
    { headers: { Authorization: `Bearer ${t}`, 'Content-Type': 'application/json' }, tags: { senario: 'pengambilan' } });
  check(r, { 'kedudukan diterima (202)': (x) => x.status === 202 });
  if (r.status === 202) pendua.add(r.json('pendua') || 0);
}

export function pegawai(data) {
  const t = tokenSegar(data.pegawai, __ENV.KLIEN_PEMANTAU || 'pmhs-pemantau-ujian', __ENV.RAHSIA_PEMANTAU || 'pmhs-pemantau-dev-secret');
  const h = { headers: { Authorization: `Bearer ${t}` }, tags: { senario: 'pegawai' } };
  const r = http.batch([
    ['GET', `${API}/api/telematik/kedudukan-terkini?syarikat=${SYARIKAT}`, null, h],
    ['GET', `${API}/api/amaran?had=50`, null, h],
    ['GET', `${API}/api/papan-pemuka`, null, h],
  ]);
  r.forEach((x) => check(x, { 'bacaan pegawai 200': (y) => y.status === 200 }));
  sleep(2);
}

export function awam() {
  const h = { tags: { senario: 'awam' } };
  const r = http.batch([
    ['GET', `${API}/api/jp/v1/hentian/berdekatan?lat=3.139&lon=101.687`, null, h],
    ['GET', `${API}/api/jp/v1/notis`, null, h],
    ['GET', `${API}/api/awam/pengumuman`, null, h],
  ]);
  r.forEach((x) => {
    if (x.status === 429) dihadkan.add(1); // the public rate limit doing its job, not a failure
    check(x, { 'awam 200 atau 429': (y) => y.status === 200 || y.status === 429 });
  });
  sleep(3);
}
