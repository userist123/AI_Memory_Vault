# LogAnalyzer - unwired components

Re-checked on 2026-12-22, when the code with no production consumer was removed from the product.

**Removed** (they were compiled into the program and nothing called them), with the tests that tested only them:

- Parsers (`LogAnalyzer.Infrastructure/Parsers`): `AmcacheShimcacheParser`, `AntiForensicsArtifactsParser`, `BrowserForensicsParser`, `CrossPlatformLogsParser`, `EvtxCarverEngine`, `LnkParserPlugin`, `M365EntraIdLogsParser`, the legacy `MftParser`, `PrefetchParserPlugin`, `RdpBitmapCacheParser`, `RegistryParser`, `ShimcacheParserPlugin`, `SrumParser`, `UsbForensicsParser`, `UserActivityParser`, `VolatilityBridgeParser`.
- Services (`LogAnalyzer.Core/Services`): `CaseSnapshotService`, `CaseUcoExportService`, `DfirCasePackagingService`, `DnsTunnelingClassifier`, `EntropyFeatureExtractor`, `HtmlReportService`, `Nis2NotificationService`, `ProcessLineageCorrelator`, `SecurityEventIngestionService`, `SigmaTranspilerService`, `StixBundleExportService`, `SuperTimelineExportService`.
- Models (`LogAnalyzer.Core/Models`): `CopilotInvestigationResult`, `KnowledgeBaseEntry`, `CorrelatedProcessNode`, `SecurityEventRecord`.
- `LogAnalyzer.Connectors/Network/SiemForwarderService.cs`: the product sends nothing to a SIEM and has no code for it.

The product therefore has no NIS2 notification draft, no CASE/UCO, STIX-bundle or Plaso export, no KQL/SPL rule conversion and no SIEM forwarding. Bringing any of them back means writing it again, with a production consumer from the start (Global Production-Consumer Rule).

**Compiled and registered, never started (still in the source):** `LogAnalyzer.Connectors/Collection/UdpSyslogReceiver.cs`. Arhipelag and Continent register it (`NetworkComposition.cs`, `UnclassifiedComposition.cs`), but no production code calls `StartSyslogListener`, so the product receives no logs over syslog.

**Still in the source and looking unused to a word search, but alive:** `TermExtension` (used from XAML), `DllSearchOrder` (module initialiser), `ReportPdfText` (global using), `SpecNames` (global using).

Not edited, noted only:

- `_recovered/` holds the retired legacy application. It is not part of `LogAnalyzer.slnx`, is not built and is not shipped.
- `LogAnalyzer.Dfir.Cli` (`ladfir`) does not exist.

Sections 1-7 of `CONTRACT_AUDIT_STAGE1.md` are the audit as it was on 2026-10-08.
