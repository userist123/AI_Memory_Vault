# Politica de securitate

## Raportarea vulnerabilităților

Nu deschide issue-uri publice pentru vulnerabilități. Contactează direct maintainerul și include versiunea afectată, pașii de reproducere și impactul estimat.

## Modelul de securitate al aplicației

- **Date la rest**: bază de date criptată cu SQLCipher; secretele sunt protejate cu Windows DPAPI, per utilizator Windows.
- **Acces**: autentificare obligatorie (card și PIN; parolă numai pentru administratorul principal) și jurnal de autentificare înlănțuit și sigilat cu cheie.
- **Integritatea probelor**:
  - SHA-256 la primire;
  - probele brute sunt marcate doar-citire;
  - lanț de custodie (CSV + JSONL) și jurnal de audit per caz (înlănțuit, fără cheie);
  - golurile de probă sunt raportate explicit (NOT_AVAILABLE / FAILED / PARTIAL), nu ascunse.
- **Integritatea programului**:
  - bibliotecile native sunt verificate la pornire după un manifest încorporat;
  - pornirea ca administrator dintr-un folder în care utilizatorii obișnuiți pot scrie este refuzată;
  - pachetul are `SHA256SUMS`, SBOM și un fișier `.sha256` pentru arhivă.
- **Semnătură Authenticode**: executabilul este semnat **numai** când furnizorul a configurat semnarea (certificat și marcă temporală). O versiune semnată refuză să pornească dacă executabilul a fost modificat. Fără semnătură se poate verifica integritatea, nu autorul, iar SmartScreen poate afișa un avertisment.
- **Licențiere offline**:
  - licența este legată de Hardware ID, de modul și de capabilități și are dată de expirare;
  - este semnată ECDSA P-256 cu o cheie privată ținută offline; aplicația are doar cheia publică și refuză orice licență fără ea;
  - la expirare, aplicația pornește numai în citire;
  - schema veche (hash cu salt inclus în binar) a fost eliminată; cheile emise cu ea sunt refuzate;
  - licențele `LA1` (fără modul) sunt încă acceptate de orice ediție cu aceeași cheie publică; emitentul folosește numai `LA2`;
  - nu există retragere de la distanță a unei licențe;
  - instrumentele de emitere (`LogAnalyzer.LicenseManager`, `LogAnalyzer.KeyGen`, `Generate-LicenseKey.ps1`) nu se livrează clienților;
  - fișierele `license.lic` nu se includ în pachete (CI-ul verifică acest lucru).
- **CI/CD**: actions fixate pe SHA; permisiuni `contents: read`; versiuni de pachete blocate; verificare de vulnerabilități cunoscute.

## Limitări cunoscute

- Controalele oferă integritate și trasabilitate la nivel de aplicație. Nu reprezintă certificare sau acreditare ORNISS, ISO/IEC 27037, Common Criteria sau un mecanism juridic de inalterabilitate.
- Un administrator local controlează stația; aplicația poate evidenția modificări, nu le poate împiedica.
- DPAPI leagă secretele de contul Windows. Mutarea pe alt cont sau pe altă stație nu le păstrează.
- Hardware ID-ul depinde de procesor și de placa de bază. Dacă una dintre ele se schimbă, licența trebuie reemisă.
- Lista completă: `docs/utilizare/NOTE_DE_LANSARE.md`.

## Versiuni suportate

| Versiune | Suport |
|----------|--------|
| 1.0.0 | remedieri de securitate pe baza efortului rezonabil, dacă contractul nu prevede altfel |
| versiunile anterioare (de dezvoltare și demonstrație) | fără suport |
