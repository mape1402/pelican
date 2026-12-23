# Pelican delivery verification

The migration evaluates seven projects. Only Pelican.Mediator and Pelican.Testing are packable; each supports net8.0, net9.0 and net10.0. The three test suites, fixture library and BCL-only symbol verifier remain non-packable. Public IDs, MinVer behavior, runtime dependency versions and portable snupkg output are preserved. Internal verification versions do not select public SemVer or edit release markers.

## Read-only source verification

The main/PR workflow restores with all-severity direct/transitive NuGet audit, builds the complete solution, executes all three suites on every supported runtime, runs analyzers and requires complete vulnerability reports tied to every restored project/framework. It has contents-read permission and no publishing credential. Main revisions have separate non-cancelling verification identities.

The original strict restore failed on the moderate Microsoft.Build.Tasks.Git 8.0.0 advisory GHSA-23fw-v26w-5fgq. The central SourceLink build dependency moves from 8.0.0 to 10.0.405, which resolves the corrected matching Git task. No advisory suppression is added. ReportGenerator 5.6.4 is a pinned private test/build dependency, included in the solution audit; it is absent from published runtime dependency metadata.

Coverage merges the three net8 suite reports with the restored ReportGenerator tool and requires exactly the two reviewed library assemblies. Tests and fixture assemblies do not contribute to the gate. Missing/ambiguous reports, omitted/substituted assemblies, incomplete counts, audit errors and vulnerability findings fail closed. All three suites still execute on net9 and net10.

The measured baseline is 290/345 lines (84.0579%) and 70/114 branches (61.4035%). There was no previous numeric workflow floor. The candidate proposes **84% lines and 61% branches**, pending explicit reviewer agreement; this is not an established global policy or an activation approval. The inventory records the proposal and its pending state.

Use Python 3.12 and the .NET 8/9/10 SDK/runtime set in a fresh checkout:

```sh
python -m unittest discover -s eng/tests -v
python eng/verify.py restore --version 0.0.0-local.1
python eng/verify.py build --version 0.0.0-local.1
python eng/verify.py test --version 0.0.0-local.1
python eng/verify.py analyzers --version 0.0.0-local.1
python eng/audit.py
```

Use the same explicit verification version for restore/build/test/pack. Source CI keeps SourceLink enabled and checks out actual Git history. The initial VM evidence used a Git-blob-verified export: its ordinary build retained 12 missing-SCM/SourceLink warnings. Local analyzer and package-fixture checks explicitly excluded SCM/SourceLink generation; that is not full Git-history or package SourceLink qualification, and those exclusions are absent from committed source commands/workflows.

## Publication and remaining adoption

The old manual public publisher, forced tag updates and skip-duplicate pushes are removed from the source workflows. Private publication belongs to the authorized separate controller after exact successful source-main identity and explicit profile qualification. This source candidate alone activates no registry entry. Coordinate the paired profile, reviewed activation boundary and first authoritative private publication/privacy/consumer evidence before source-main integration.

The release-source workflow is read-only. It rejects main, PRs, unrelated branches and mismatched stable marker/changelog shapes. Those checks confer no human acceptance authority. Pelican currently has no .release marker; accepted release preparation must create the required marker and release metadata only after the complete source/dependency cohort is explicitly accepted. This migration selects no stable release version.

The prior publisher explicitly submitted snupkg files. Preserve that capability with a reviewed public symbol policy and actual post-publication symbol verification; do not silently replace it with retain-only. The proposed paired controller profile preserves `publish-snupkg` and invokes `python eng/verify_public_symbols.py`; profile review, coverage agreement and activation remain pending. Public publication still requires accepted release source, current human acceptance of the complete cohort, final stable qualification and all applicable gates. No private/public package was uploaded by the initial VM qualification.

Initial VM evidence: 9 tests per runtime (5 mediator and 4 testing cases), 24 policy/evidence tests, a clean five-project/fifteen-framework audit, two fixture primary packages plus portable symbols, and two independent fresh-cache locked consumers. The consumers perform real mediator dispatch and testing-trace assertions on all three runtimes. This is fixture-only qualification, not review, QA/UAT, registry privacy or public symbol availability.

Track remaining review, coverage agreement, controller/symbol adoption and activation in EC-343. Rollback before integration affects only the owned migration branch; retain existing packages and shared services.

## Public symbol checks

The BCL-only .NET 8 verifier downloads the exact two primary nupkg files from public NuGet, checks their ID, stable version and all six framework assemblies, then reads PE debug metadata without loading or executing downloaded code. For each assembly it requests the portable PDB by the standard GUID/FFFFFFFF symbol key and checksum header. It verifies the portable PDB identity and the compiler-advertised normalized content checksum. HTTP success alone cannot establish matching symbols.

The wrapper requires `PUBLIC_FEED_ONLY=true`, an exact stable `PUBLIC_VERSION` and fresh `DELIVERY_OUTPUT`. It strips publisher/agent/source credentials and restores the non-packable tool using an isolated public-only configuration and build outputs. Only HTTPS NuGet origins and a single bounded redirect to the public NuGet symbol service's named storage family are accepted. Signed redirect queries are never recorded; downloaded bodies and expanded archive entries are bounded. Missing packages/frameworks, substituted symbols, malformed metadata, unsafe redirects and transport failures return nonzero and retain failed evidence.

Protocol tests use actual locally built PE/PDB pairs inside synthetic transport envelopes; those envelopes do not prove historical or release-candidate package framework contents. A read-only historical 2.0.0 probe reached symbols.nuget.org and its public storage redirect, but this VM's proxy rejected the storage tunnel with 403. Historical public symbol availability therefore remains unverified. No network policy was changed or bypassed. An allowed storage route is still required for a real post-publication pass, followed by verification of the actually accepted release version. Neither protocol tests nor a historical probe authorize publication or establish current-cohort acceptance.
