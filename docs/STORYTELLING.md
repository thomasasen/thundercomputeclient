# Painted Fantasy v4.1 (Storytelling)
  
Separater LLM-Modus unter **Instanzen**, kein ComfyUI-Workflow. Das externe Modellprofil und der Bootstrap werden an Commit `30ec437a1ff20054a802fc157b47fc870740fab2` von `thomasasen/runpodllms` gebunden. Der vorhandene GitHub-PAT muss zusätzlich Contents: Read für dieses private Repository erhalten. Keine GitHub-Zugangsdaten gelangen auf den GPU-Pod.

1. RTX A6000 (48 GB) als Standard wählen. Alternativ L40 oder A100. Eine einzelne GPU, 80 GB Disk. Live-Tarif und vorhandenes Limit werden vor kostenpflichtigem Create geprüft, keine automatische GPU-Ausweichwahl. Ein vorhandener Pod kann manuell ausgewählt werden.
2. RUNNING-Pod wählen und **Painted Fantasy starten …**. Vor dem Download werden GPU und Speicher geprüft. Der 25,1-GB-Download und die gepinnte llama.cpp-Runtime laufen getrennt von ComfyUI, im Verzeichnis `~/.thunder-story`.
3. **Storytelling / API öffnen** prüft authentifiziert die Modell-ID und öffnet einen privaten SSH-Tunnel auf `127.0.0.1:8000`. Bei einem noch laufenden Download später erneut klicken; Fortschritt steht dann im Log. Der bisherige ComfyUI-Tunnel wird durch den Storytelling-Tunnel ersetzt; der Poddienst wird nicht gestoppt.
4. **API-Key kopieren** überträgt den zufällig erzeugten, im Credential Manager gespeicherten Key in die Zwischenablage. Schlüssel ausschließlich lokal in OpenCode als Umgebungsvariable `PAINTED_FANTASY_API_KEY` setzen, nicht in JSON oder Logs; Zwischenablage danach leeren.
5. [OpenCode-Konfigurationsbeispiel](https://github.com/thomasasen/runpodllms/blob/30ec437a1ff20054a802fc157b47fc870740fab2/models/painted-fantasy-v41-q8/opencode.json) in die existierende Konfiguration integrieren. BaseURL `http://127.0.0.1:8000/v1`, Modell `painted-fantasy-v41-q8`. OpenCode-Tool-Calling ist nicht getestet; als Schreibmodell nutzen. Die native llama.cpp-Weboberfläche ist ebenfalls verfügbar.

Kein öffentlicher Port, kein automatisches Löschen eines Pods. Das Schließen des Clients beendet den Tunnel, nicht den kostenpflichtigen Pod. Ein kostenpflichtiger Hardware-/Inference-Livetest fehlt. Die Storytelling-Qualität auf Deutsch ist noch nicht praktisch verglichen.
