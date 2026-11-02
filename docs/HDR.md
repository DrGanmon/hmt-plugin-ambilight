# HDR-Übertragung und automatische Tabellenauswahl

Auf dem geprüften Samsung QE65QN85AATXXH mit Tizen 6 werden SDR, PQ und HLG nativ unterschieden. Die Automatik verwendet jetzt **getrennte, am VideoPost-Ausgang vermessene PQ- und HLG-Tabellen**. Das frühere, aus Fotos angenäherte HLG-Profil ist nur noch ein historischer Rückfallweg.

## Verarbeitung

Die native Aufnahmeanforderung bleibt 960 × 540, VideoPost Modus 1, Ziel 20 FPS. Kleinere native Anforderungen hatten nur einen Ausschnitt geliefert. Das vollständige tatsächlich zurückgegebene Bild wird für HDR auf 256 × 144 abgetastet. Korrektur und LED-Berechnung erfolgen auf HyperHDR. Der TV packt nur die Bilddaten; Aufnahme und Sender laufen getrennt und bauen keine Bildwarteschlange auf.

Die gemeinsame HyperHDR-Datei `lut_lin_tables.3d` enthält drei Abschnitte mit jeweils 256³ RGB-Einträgen:

| Quelle | Transport | Verwendete Tabelle |
| --- | --- | --- |
| SDR | 64 × 36 PNG über JSON/WebSocket | HDR-LUT wird umgangen |
| PQ / HDR10 | FlatBuffers RawImage mit Y/U/V als drei Koordinaten | Abschnitt 0: vermessene PQ-Korrektur |
| HLG | FlatBuffers NV12 | Abschnitt 1: vermessene HLG-Korrektur |
| Allgemeines SDR-YUV | derzeit kein Produktionspfad | Abschnitt 2: begrenztes BT.709 |

**Abschnitt 0 ist für diesen angepassten TV-Sender reserviert.** Das RawImage-Paket trägt bewusst YUV-Koordinaten statt normaler RGB-Pixel. Ein beliebiger anderer RGB-HDR-Client oder USB-Grabber darf diese LUT deshalb nicht gemeinsam verwenden. Auf dem eingerichteten Server ist der andere Video-Grabber inaktiv. Der benutzerdefinierte Transport wird durch einen Strukturtest und durch Vergleich der tatsächlich vom Server ausgegebenen Pixel geprüft.

Die PQ-Pakete werden in kleinen Segmenten geschrieben, damit pro Bild kein großer zusammenhängender .NET-Puffer auf dem TV entsteht. Das vermeidet die im ersten Versuch beobachteten häufigen vollständigen Garbage Collections. HyperHDRs FlatBuffers-Option `hdrToneMapping` bleibt eingeschaltet; die konkurrierende USB-Tonemapping-Automatik ist ausgeschaltet.

## Erkennung und Umschaltung

`NativeHdrMonitor` liest einmal pro Sekunde in einem eigenen Thread `avoc_get_hdr_status(int*)` und `avoc_get_hdr_type(int*)` aus `libavoc.so`. Eigene, per FFprobe geprüfte HEVC-Testclips bestätigten auf diesem Gerät:

| Quelle | Status | Typ | Profil |
| --- | --- | --- | --- |
| BT.709 SDR | 0 | 0 | sdr |
| BT.2020 / SMPTE ST 2084 | 1 | 1 | pq |
| BT.2020 / ARIB STD-B67 | 1 | 2 | hlg |

Zwei aufeinanderfolgende Messungen bestätigen ein Format. Andere Typcodes bleiben unbekannt; HDR10+ wurde nicht separat validiert. Drei fehlerhafte Abfragen führen zum SDR-Rückfall. Die öffentlichen TV-Fähigkeitsangaben allein reichen für diese Erkennung nicht aus.

Im Automatikbetrieb startet der Helper den Runner auch bei PQ↔HLG neu und wählt das passende Paketformat. Sobald die rohe Formatmeldung nicht mehr zum laufenden Profil passt, pausiert der Sender, bis die bestätigte Umschaltung erfolgt ist. Ein unpassendes HDR-Profil wird so während des Übergangs nicht weitergesendet. Der Einschaltwunsch und die Automatik bleiben persistent gespeichert; der bestehende Autostart-Monitor übernimmt die Wiederaufnahme. Diese Erweiterung wurde live umgeschaltet; ein erneuter vollständiger Kaltstarttest ist noch offen.

## Herleitung der Tabellen und Grenzen

Die VideoPost-Aufnahme enthält bereits vom TV verarbeitete Werte. Bei identischen digitalen Graustufen lieferte beispielsweise der mittlere Eingangswert 128 in der Aufnahme Y=107 bei SDR, 82 bei PQ und 58 bei HLG. Die Quell-EOTF direkt auf diese Aufnahme anzuwenden würde die Verarbeitung doppelt beziehungsweise falsch berücksichtigen.

`tools/hdr_calibration.py` erzeugt deshalb je Format einen bekannten BT.2020-Farbwürfel mit 9³ = 729 Messfeldern und zusätzlich 24 unabhängige Prüffelder. PQ wird mit ST-2084 kodiert, HLG mit seiner szenenabhängigen OOTF und OETF; die Testquelle hat 1000 Nits Spitzenluminanz. FFmpeg/libx265 erzeugt verlustfrei kodierte 10-Bit-HEVC-Clips mit geprüften Metadaten. Die Referenzberechnung verwendet lineares BT.2020 → BT.709, 203 Nits Referenz und eine gemeinsame Maximal-Kanal-Reinhard-Kompression; negative Gamutanteile werden zum Grauwert komprimiert und das Ergebnis sRGB-kodiert. Dies ist eine ausdrücklich gewählte Ausgabeabbildung, keine Messung der exakten TV-Panelkennlinie.

Die Sammlung wartet auf bestätigte stabile Wiedergabe und liest die tatsächlichen nativen YUV-Ebenen. Identische erfasste YUV-Tripel werden zusammengeführt und ihre Ziele gemittelt. Zwischen den gemessenen Koordinaten wird linear in 3D interpoliert, außerhalb der konvexen Hülle der nächste Messwert verwendet. Aufnahmedaten, Tabellen und signierte Pakete bleiben Git-ignoriert.

Die unabhängigen Prüffelder ergaben folgende Fehler gegen die gewählte Referenz, pro 8-Bit-Farbkanal:

| Profil | Mittlerer absoluter Fehler | 95. Perzentil | Größter Fehler |
| --- | --- | --- | --- |
| PQ | 2,57 / 255 | 10 / 255 | 15 / 255 |
| HLG | 7,40 / 255 | 20,15 / 255 | 90 / 255 |

Die großen HLG-Ausreißer betreffen stark gesättigte Farben. Unterschiedliche Quellfarben können in der bereits verarbeiteten 8-Bit-Aufnahme auf dieselben YUV-Werte fallen. Eine LUT kann diese verlorenen Unterschiede nicht rekonstruieren. Auch TV-Bildverarbeitung, Inhalt und Spitzenhelligkeit können die Messung beeinflussen. Die Tabellen sind somit eine gerätespezifische Näherung mit geprüfter Auswahl, keine universelle oder farbmetrisch perfekte HDR-Kalibrierung. Die Erzeugung verweigert die Veröffentlichung oberhalb von 8 mittlerem Fehler oder 25 beim 95. Perzentil; der maximale Fehler bleibt zusätzlich sichtbar.

Im Livevergleich stimmte HyperHDRs Ausgabe mit dem aus denselben YUV-Aufnahmewerten erwarteten Tabellenergebnis im Mittel auf 0,40 (PQ) beziehungsweise 0,50 (HLG) von 255 überein. Damit ist die tatsächliche Verwendung beider Tabellen überprüft, unabhängig von ihrer Referenzgenauigkeit. Die Aufnahme bleibt auf die TV-Rate von ungefähr 14–16 echten Bildern/s begrenzt.

Die LED-Nachverarbeitung bleibt bei Gamma 2,2, Helligkeitsverstärkung 1 und Sättigung 1; WLEDs Echtzeit-Gamma ist deaktiviert. SDR umgeht die HDR-Korrektur: Das vorher aktivierte HDR-Profil hatte unterschiedliche SDR-Farbstufen zusammenfallen lassen.

## Reproduzieren

Benötigt werden die privaten Einstellungen und Signaturen gemäß README, Python 3 mit NumPy, SciPy, Pillow und websocket-client, FFmpeg/FFprobe mit libx265 und die Systembibliothek libzstd. Die lokalen Zusatzpfade `local/hdr-python` und `local/python-libs` werden berücksichtigt. Eine Python-Umgebung mit nativen NumPy-/SciPy-/Pillow-Bibliotheken muss zu deren Python-Version passen.

```sh
python3 tools/hdr_calibration.py generate
python3 tools/hdr_calibration.py collect
python3 tools/hdr_calibration.py build
python3 tests/hdr_separated_test.py
python3 tools/hyperhdr.py install-hdr
python3 tools/build.py                       # Plugin-Paket mit den neuen Tabellen
# Paket auf http://<TV-IP>:8097/hmt installieren (Tab „Kern“)
python3 tools/hdr_calibration.py validate-live
python3 tools/hdr_format_probe.py --test-clips
```

`collect` und `validate-live` ersetzen die HyperTizen-Oberfläche vorübergehend durch einen signierten AVPlay-Testplayer; der Helper bleibt aktiv. Sie unterbrechen dabei die aktuelle Wiedergabe. Im `finally`-Block wird die normale UI aus `dist/` zurückinstalliert, der Player versucht YouTube zu öffnen, und der kurzzeitige Clip-HTTP-Server beendet sich. Bei hartem Prozessabbruch kann `python3 tools/tv.py update` die normale UI wiederherstellen. Keine zusätzliche öffentliche App oder dauerhafter HTTP-Server ist erforderlich.

Ergebnisse stehen unter `local/hdr-calibration/`, die kombinierte LUT samt Prüfsummen und Validierung unter `local/hdr-separated-lut/`. Die Messungen vor einem neuen `collect` bei Bedarf privat kopieren. `generate` verwendet vorhandene Clips wieder; nach Änderungen am Generator die betroffenen Clips löschen und erneut erzeugen. `validate-live` prüft PQ und HLG anhand der empfangenen Serverbilder; `--test-clips` prüft zusätzlich den automatischen SDR-Bypass. Die aktiven Tabellen werden durch `hdr-tables.json` an das signierte Helper-Paket gebunden. Installation und Paketprüfung prüfen Hashes und Abschnittsbelegung.

In `private/settings.json` setzt `hdr_automatic: true` die Automatik, `hdr_enabled` den manuellen Startwert und `hdr_profile: "pq"` beziehungsweise `"hlg"` dessen Profil. Auf ungeprüften Geräten bleibt die Automatik im öffentlichen Beispiel ausgeschaltet. `install-hdr` sichert die HyperHDR-Konfiguration privat, installiert die LUT über eine authentifizierte API und aktiviert den FlatBuffers-HDR-Eingang. Für die LUT läuft nur während des Downloads ein lokaler HTTP-Server mit zufälligem Pfad.

Für einen ausdrücklich gewählten historischen Rückfall erzeugt `tools/build_hdr_lut.py` weiterhin das alte Foto-Profil unter `local/hdr-lut/`; `tests/hdr_lut_test.py` prüft nur dieses alte Profil. Installation mit explizitem `--lut-dir` allein ist kein vollständiger Rückfall: Dazu müssen auch die alten, passend signierten TV-Pakete und deren Konfiguration zurückgespielt werden. Vor dieser Umstellung wurden sie privat unter `private/backups/before-separated-hdr/` gesichert.

## Diagnose und Prüfungen

`python3 tools/tv.py status` (hack-my-tizen-server) zeigt `activeHdrProfile`, `activeLutSection` (0, 1 oder -1 für SDR), `hdrTableSet` als SHA256, `configuredHdrProfile`, `hdrTablesReady`, `waitingForHdrProfile` und die nativen Werte unter `hdrDetection`. PQ meldet `hyperhdr-pq-yuv444`, HLG `hyperhdr-hlg-nv12`, SDR `hyperhdr-png`. In der Oberfläche stehen erkannter Quellmodus und aktive Tabelle getrennt.

```sh
make test test-hdr-auto test-flat
make test-hdr-separated
python3 sdk/tools/git_guard.py --public
```

Die FlatBuffers-Tests prüfen Registrierung, NV12 und die exakten YUV-Koordinaten im segmentierten RawImage-Paket. Helper-/Runner-Tests prüfen Stabilisierung, PQ↔HLG-Neustarts, SDR-Rückfall, ungültige Daten, manuelle Übersteuerung und erhaltenen Einschaltwunsch. Der Tabellen-Test prüft Abschnittsreihenfolge, Messdatenbindung, beide Hashes, unabhängige Prüffelder und SDR-Endpunkte.

Die native Capture-Hülle meldet Formatkennung 1 (laut ihrer Stringtabelle YUV422), füllt hier tatsächlich aber nur NV12-Chroma. Daher wird weiter die beobachtete NV12-Belegung verwendet und `reportedFormat` getrennt von `captureFormat` angezeigt. Die gemeldeten Ebenengrößen sind Pufferkapazitäten. Formatkennung und Pufferkapazität allein bestimmen weder HDR noch Chroma-Anordnung.

Ein Rohdump wird durch authentifiziertes Staging von `ht-dump.request.json` angefordert und erzeugt einmalig `ht-native-header.bin`, `ht-native-y.bin` und `ht-native-uv.bin` im SDK-Verzeichnis. Nach privatem Herunterladen die TV-Dateien wieder löschen. Der lokale SDR-Vorschauschnappschuss ist kein HDR-LUT-Vergleich; hierfür die HyperHDR-Liveansicht verwenden.
