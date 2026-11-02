# hmt-plugin-ambilight: TV-Bild → HyperHDR → LEDs

Plugin für den hack-my-tizen-Server (Repository **hack-my-tizen-server**, Schnittstellen in `docs/ARCHITECTURE.md`
dort). Es nimmt das TV-Bild auf und schickt es an HyperHDR, das daraus die LEDs (WLED „TV Light“) ansteuert.

- Capture-Modus 1 / VideoPost, Ziel 20 Bilder/s, Aufnahme 960 × 540.
- **SDR:** 64 × 36 PNG an HyperHDR (Priorität 99).
- **HDR:** NV12/YUV über FlatBuffers. Die getrennten PQ-/HLG-Tabellen wählt der Runner automatisch nach dem
  Signal (`docs/HDR.md`).
- Der Runner läuft unter dem Prozessnamen `/usr/bin/tzcapturesample`, den Samsungs Aufnahmebibliothek verlangt
  (`argv0` in `plugin.json`).
- Einstellungen auf der Setup-Seite: HyperHDR-Adresse, Bilder/s, Aufnahmemodus und -größe, HDR-Automatik bzw.
  manuelles Profil.

## Aufbau

| Pfad | Inhalt |
|---|---|
| `plugin.json` | Manifest: Prozess, Einstellungen |
| `src/runner/` | Runner (C#, .NET 3.1 auf dem TV): Aufnahme, PNG/NV12, FlatBuffers, HDR-Erkennung, Anbindung an den Server (`HmtPlugin.cs`) |
| `src/common/` | YUV-Ebenen, Bildmathematik, Aufnahmetypen |
| `src/diagnostics/hdr-player/` | AVPlay-Testplayer für HDR-Kalibrierung und Formatprüfung |
| `tools/` | Bau (`build.py`), HDR-Kalibrierung und -Tabellen, HyperHDR-Konfiguration, native Formatanalyse |
| `tests/` | FlatBuffers/NV12, YUV-Ebenen, HDR-Zustand, LUTs |
| `docs/HDR.md` | HDR-Messung, Tabellen, Validierung |
| `sdk/` | Submodul **hmt-sdk** (Plugin-Client, Bau- und Signierwerkzeuge, Commit-Schutz) |

## Abhängigkeiten

- **hmt-sdk** als Submodul `sdk/` (Plugin-Client, Bau- und Signierwerkzeuge).
- **Zur Laufzeit:** hack-my-tizen-server (API 1) auf dem TV und ein HyperHDR-Server im Netz (`hyperhdr_url`).
  Weitere Plugins braucht es nicht.

## Voraussetzungen zum Bauen

- Linux x64, **Python 3** mit `cryptography`, **Node.js** (Paketprüfung).
- **.NET SDK** (getestet 8.0.427) unter `local/toolchain/dotnet/` oder im PATH, NuGet-Cache unter `local/nuget/` mit den
  .NET-3.1-Referenzpaketen; der Bau läuft offline (`sdk/config/NuGet.offline.config`).
- **Arbeitsordner** mit `private/`, `local/` und `dist/` (README von hmt-sdk).
- **Plugin-Signierschlüssel** `private/signing/plugin-signing.pem`, einmalig mit
  `python3 sdk/tools/build_plugin.py --init-key` angelegt. Der Server muss mit dem passenden öffentlichen Schlüssel
  gebaut sein, sonst lehnt er das Paket ab.
- Für die Paketprüfung beim Bau: `hack-my-tizen-server` im Arbeitsordner daneben (sonst `SKIP verify`).
- **Nur für die HDR-Kalibrierung** (`docs/HDR.md`), nicht für den normalen Bau: NumPy, SciPy, Pillow,
  websocket-client, FFmpeg/FFprobe mit libx265, libzstd. Für den Testplayer zusätzlich die Tizen-Signaturdateien
  und `tv_ip` aus `private/settings.json`.

## Bauen und testen

```sh
git submodule update --init
python3 sdk/tools/git_guard.py --install   # Commit-Schutz
make build    # local/plugins/ambilight-<version>.hmtp (mit HDR-Tabellen, falls local/hdr-separated-lut/ sie enthält)
make test     # C#-Tests nutzen den gebauten Runner
```

Installiert wird das Paket auf `http://<TV-IP>:8097/hmt` (Tab „Kern“ → Plugin installieren). Alle Eingriffe am TV
nur nach den Regeln in `AGENTS.md`.

## Herkunft und Lizenzen Dritter

- **HyperTizen** (<https://github.com/reisxd/HyperTizen>, GPL-3.0): Der Runner ist daraus weiterentwickelt.
- **q80a-debloat** (<https://github.com/rpf16rj/q80a-debloat>): Referenz für das PPI-Speicherlayout. Das Repository
  nennt keine Lizenz; nach der bisherigen Projektdoku diente es nur als Layout-Referenz.

## Lizenz

**GPL-3.0** (`LICENSE`), weil der Runner aus HyperTizen (GPL-3.0) weiterentwickelt ist. Das eingebundene hmt-sdk
steht unter MIT. Das Plugin-Paket enthält beide Lizenztexte (`LICENSE`, `LICENSE-hmt-sdk`).
