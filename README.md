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

## Bauen und testen

Voraussetzung ist der hack-my-tizen-Arbeitsordner mit `private/`, `local/` und `dist/` (README von hmt-sdk).

```sh
git submodule update --init
python3 sdk/tools/git_guard.py --install   # Commit-Schutz
make build    # local/plugins/ambilight-<version>.hmtp, geprüft mit dem Paket-Parser des Servers
make test     # C#-Tests nutzen den gebauten Runner
```

Installiert wird das Paket auf `http://<TV-IP>:8097/hmt` (Tab „Kern“ → Plugin installieren). Alle Eingriffe am TV
nur nach den Regeln in `AGENTS.md`.

## Herkunft

Der Runner stammt aus HyperTizen (<https://github.com/reisxd/HyperTizen>, GPL-3.0, `LICENSE`).
