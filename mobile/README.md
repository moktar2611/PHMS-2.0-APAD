# PMHS 2.0 mobile apps (Flutter)

| Folder | What |
|---|---|
| `pmhs_teras` | Shared package: API client, offline queue, models, BM/EN text, theme |
| `pmhs_awam` | Public app: journey planner, departure boards, nearby stops, notices, complaints (QR scan) |
| `pmhs_pemandu` | Driver app: home, daily check with signature, SOS, messages, facilities, points |

Needs Flutter 3.50+ (material_ui package).

```bash
cd mobile/pmhs_teras && flutter test
cd ../pmhs_awam && flutter test && flutter run --dart-define=PMHS_API=http://10.0.2.2:5100/
cd ../pmhs_pemandu && flutter test && flutter run --dart-define=PMHS_API=http://10.0.2.2:5100/ \
    --dart-define=PMHS_KEYCLOAK=http://10.0.2.2:8080/realms/pmhs
```

Build settings (`--dart-define`): `PMHS_API` (API base URL), `PMHS_KEYCLOAK` (realm issuer, driver app),
`PMHS_JUBIN` (map tile URL; the OSM default is for development only). Release builds must use HTTPS; plain HTTP is
allowed only in the Android debug manifest.

Driver sign-in: authorization code + PKCE with client `pmhs-aplikasi-pemandu` and redirect
`my.gov.apad.pmhs.pemandu:/oauth2redirect` in the system browser (Keycloak asks for the OTP). The refresh token is
kept in Android Keystore / iOS Keychain. Checks, messages and SOS sent without signal wait in an on-device queue
(oldest kept: setting `apl.jam_maks_luar_talian`) and are resent with the same client UUID.

Demo in a browser (development only): build with `--no-web-resources-cdn` and, for the driver app,
`--dart-define=PMHS_TOKEN_UJIAN=<token>` from `python3 scripts/token_pemandu_dev.py`. The web build is for demos;
the apps target Android and iOS.
