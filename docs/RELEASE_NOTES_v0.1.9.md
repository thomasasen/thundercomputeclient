# Thunder Compute Client v0.1.9

- Zentrale Workflow-Bibliothek mit getrennten Kategorien für Bild/Video (ComfyUI) und Text-KI (Painted Fantasy).
- Painted Fantasy v4.1 Q8, 32K Kontext, 1 GPU, 80 GB Disk. RTX A6000 empfohlen; L40/A100 sind alternative Optionen.
- Automatischer Textmodell-Start nach GitHub-/SSH-Vorprüfung, bestätigtem Live-Tarif, eindeutiger Pod-Erstellung und RUNNING-Status. Kein automatischer zweiter Pod.
- Private OpenCode-kompatible API über localhost:8000 und SSH, kein öffentlicher Port.
- Vorhandene ComfyUI-Workflows, Instanzverwaltung und Zugangsdaten bleiben getrennt.

[Anleitung](STORYTELLING.md). Ein kostenpflichtiger Thunder-GPU-Livetest und ein praktischer Windows-Update-Test sind noch nicht erfolgt. OpenCode-Tool-Calling und deutsche Storytelling-Qualität sind praktisch noch nicht validiert.
