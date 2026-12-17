# Thunder Compute Client v0.1.10

- Zentrale Workflow-Bibliothek mit getrennten Kategorien für Bild/Video (ComfyUI) und Text-KI (Painted Fantasy).
- Painted Fantasy v4.1 Q8, 32K Kontext, 1 GPU; Datenträger automatisch aus Anbieter-Spezifikationen (mindestens 80 GB Planungsbedarf), manuelle Eingabe optional. Live-Bereich und Tarif vor Create sichtbar. RTX A6000 empfohlen; L40/A100 sind alternative Optionen.
- Fix: keine fest vorgegebenen unzulässigen 80 GB bei A6000; dieselbe validierte Diskgröße wird angezeigt, bepreist und an Create übergeben.
- Automatischer Textmodell-Start nach GitHub-/SSH-Vorprüfung, bestätigtem Live-Tarif, eindeutiger Pod-Erstellung und RUNNING-Status. Kein automatischer zweiter Pod.
- Private OpenCode-kompatible API über localhost:8000 und SSH, kein öffentlicher Port.
- Vorhandene ComfyUI-Workflows, Instanzverwaltung und Zugangsdaten bleiben getrennt.

[Anleitung](STORYTELLING.md). Ein kostenpflichtiger Thunder-GPU-Livetest und ein praktischer Windows-Update-Test sind noch nicht erfolgt. OpenCode-Tool-Calling und deutsche Storytelling-Qualität sind praktisch noch nicht validiert.
