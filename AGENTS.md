# AGENTS.md — Rx2ClearCheck Repository & Coding Specification

> **Purpose:** Authoritative technical specification and agent instructions for maintaining, modifying, or regenerating `Rx2ClearCheck.cs`, a C# Eclipse Scripting API (ESAPI) binary plug-in script for **Varian ARIA / Eclipse v18.1**.

---

## Project Overview & Build Environment

- **Goal:** Export **`Draft`** and **`Approved`** status prescriptions for the currently open patient into **ClearCheck-compatible CSV** files saved to the ARIA server's Documents directory (`Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments)`), prompting a multi-select WPF dialog when more than one eligible prescription is found.
- **Entry Point:** Single-file ESAPI binary plug-in in `Rx2ClearCheck.cs` (`namespace VMS.TPS`, `public class Script`, `public void Execute(ScriptContext context)`).
- **Project File:** `Rx2ClearCheck.csproj`
  - **Target Framework:** `.NET Framework 4.8` (`v4.8`)
  - **Platform:** `x64` (`Debug|x64`, `Release|x64`)
  - **Output Assembly:** `Rx2ClearCheck_AllRx.esapi.dll` (OutputPath: `..\..\plugins`)
  - **ESAPI References (`Private=False`):**
    - `C:\Program Files\Varian\RTM\18.1\esapi\API\VMS.TPS.Common.Model.API.dll`
    - `C:\Program Files\Varian\RTM\18.1\esapi\API\VMS.TPS.Common.Model.Types.dll`
- **Sample Templates:** `example_template_1.csv`, `example_template_2.csv`, `example_template_3.csv` (ClearCheck reference templates in repo root).
- **Safety Rule:** Never commit patient-identifiable data (PHI) or clinic-specific secrets/overrides into this public repository. Always preserve the clinical & legal disclaimer in source comments, `README.md`, and the runtime summary `MessageBox`.

---

## Headers, Namespaces & Assembly Metadata

### Required Namespaces

```csharp
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Linq;
using System.Reflection;
using System.Text;
using System.Text.RegularExpressions;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using VMS.TPS.Common.Model.API;
using VMS.TPS.Common.Model.Types;
```

### File Header

Keep the copyright, clinical & legal disclaimer, description, and version history comment block at the top of `Rx2ClearCheck.cs`:

- **File:** `Rx2ClearCheck.cs`
- **Author:** `Xueyan Lu`
- **Copyright:** `Copyright (c) 2026 Xueyan Lu. All rights reserved.`
- **Clinical & Legal Disclaimer:** Not FDA-cleared, CE-marked, or certified as a medical device; not endorsed or supported by Varian Medical Systems or Radformation; provided `"AS IS"` without warranty; user/institution assumes sole responsibility for commissioning, clinical validation, QA, and independent verification of all exported prescriptions, dose/volume constraints, unit conversions, and ClearCheck CSV outputs prior to clinical use; author/contributors disclaim all liability.
- **History:** Includes `v1.0.0.1 - 2026-11-03 - Initial Release.` and `v1.1.0.0 - 2026-12-17 - Support Draft and Approved prescriptions, multi-select WPF dialog, and collision-safe filenames.`

### Assembly Attributes

```csharp
[assembly: AssemblyTitle("Rx2ClearCheck_AllRx")]
[assembly: AssemblyDescription("Exports Aria Draft and Approved Prescriptions to ClearCheck CSV")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("Xueyan Lu")]
[assembly: AssemblyProduct("ESAPI Prescriptions Export")]
[assembly: AssemblyCopyright("Copyright © 2026 Xueyan Lu (MIT License)")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("1.1.0")]
```

---

## Functional Requirements

### 1. Guard Checks, Course Traversal, Status Filtering, Multi-Select UI & Error Handling

- Wrap `Execute` in a `try/catch` block that displays a crash-report `MessageBox` titled `"Script Error"` on unhandled exceptions.
- If `context.Patient == null`, show `"Please open a patient first."` and return.
- Traverse `context.Patient.Courses` → `TreatmentPhases` → `Prescriptions`.
- Include **only** prescriptions where `Status` equals `"Draft"` or `"Approved"` (case-insensitive); exclude `History`, `Retired`, `Superseded`, and other statuses.
- If no Draft or Approved prescriptions are found, show `"No Draft or Approved prescriptions found for this patient's courses."` and return.
- If **more than one** eligible prescription is found, display a WPF multi-select dialog (`ShowPrescriptionSelectionDialog`):
  - Lists each prescription as `{CourseId} | {RxName} | {Status} | {DoseSummary}` (e.g., `C1 | Prostate_78Gy | Approved | 7800 cGy / 39 fx`) inside a `TextBlock` (so underscores render literally rather than as WPF access keys).
  - All prescriptions are **checked by default**.
  - Includes **Select All**, **Deselect All**, **Export**, and **Cancel** buttons; clicking **Export** with 0 checked warns and keeps the dialog open; **Cancel** exits without exporting.
- Write one CSV file per selected prescription to `MyDocuments`:
  - Default filename when `cleanRxName` is unique among selected prescriptions:
    ```text
    {Patient.Id}_{cleanRxName}_ClearCheck.csv
    ```
  - When multiple selected prescriptions share the same `cleanRxName` (case-insensitive), disambiguate with Course ID and Status:
    ```text
    {Patient.Id}_{cleanRxName}_{cleanCourseId}_{cleanStatus}_ClearCheck.csv
    ```
    (and append `_2`, `_3`, etc. if a filename collision still occurs).
  - `rxName` is `!string.IsNullOrEmpty(rx.Name) ? rx.Name : rx.Id`, with invalid filename characters replaced by `"_"`.
- Consolidate all export results, deduplicated warnings, and the clinical disclaimer into a **single combined `MessageBox`** displayed at the end of execution.

### 2. Units, Culture & Numeric Precision

- **Dose Unit Normalization:** Convert `Gy` to `cGy` (multiply by `100`) so all exported doses are in `cGy`.
- **Culture & `NaN` Handling:** Format all numbers using `CultureInfo.InvariantCulture` (`.` decimal separator). Output an empty string (`""`) when a value is `NaN`.
- **Precision & Truncation:** Retain up to **3 decimal places** without truncating 3-decimal numbers down to 2. Truncate (do not round) numbers with more than 3 decimal places using:
  ```csharp
  Math.Truncate(val * 1000.0) / 1000.0
  ```
  and format with `"0.###"`.

### 3. Structure ID Normalization & Bilateral Splitting

Apply the following transformations to OAR structure IDs in `ParseStructureIds` (matching is case-insensitive):

| Condition | Output Structure ID(s) | Example |
| :--- | :--- | :--- |
| OAR name contains both `"kidney"` and `"each"` | Split into two entries: `Kidney_L` and `Kidney_R` | `Kidneys(each)`, `Kidneys (each)`, `kidney each` → `Kidney_L`, `Kidney_R` |
| OAR name contains both `"parotid"` and `"each"` | Split into two entries: `Parotid_L` and `Parotid_R` | `Parotids (each)` → `Parotid_L`, `Parotid_R` |
| All other structure IDs | Replace whitespace sequences (`\s+`) with `_` | `Kidney R` → `Kidney_R` |

Target IDs are normalized via `target.TargetId.Trim().Replace(" ", "_")`.

### 4. ClearCheck CSV Structure (20 Columns)

- **Metadata Header Block:** Output the standard `#ConstraintsTemplate` header block:
  - `TemplateName` = `rxName`
  - `IsTemplateActive` = `"True"`
  - `IsBedTemplate` = `"False"`
  - `IsEqd2Template` = `"False"`
  - `TemplateApprovalStatus` = `"Unapproved"`
  - `UseEclipsePlanPrescription` = `"False"`
  - `EclipsePlanTotalDose` = primary (lowest-dose) target total dose in `cGy`
  - `EclipsePlanNumberOfFractions` = primary target fractions
  - `EclipsePlanDosePerFraction` = primary target dose per fraction in `cGy`
  - `EclipsePlanPrescribedPercentage` = `"100"`
  - `EclipsePlanNormalizationValue` = `""`
  - `TemplateNotes` = `""`
- **Column Header Row (20 columns):**
  ```csv
  "PriorityLevel","StructureId","StructureAliases","StructureIdInPlan","StructureType","PrescriptionId","PrescriptionTotalDose","ConstraintType","GreaterLessThan","DoseIdeal","DoseLimit","IsDoseRelative","VolumeIdeal","VolumeLimit","VolumeAbsOrRel","AlphaBetaRatio","IsGuidelineConditionOnly","IsReportOnly","Comment","JsonBlob"
  ```
- **Constraint Rows:** Format every constraint row with **20 double-quoted fields** ending with `"False","False","",""`.

### 5. Target Doses, Un-leveled Targets & OAR Dose Anchoring

1. **Minimum Target Dose Discovery:**
   - Scan `rx.Targets` to find the lowest positive total dose (`DosePerFraction.Dose * NumberOfFractions`, converted to `cGy` if in `Gy`).
   - Store this target as `primaryTarget`, its normalized `TargetId` as `minTargetRxId`, and its formatted dose string as `minTotalDoseSafeStr`.
2. **Standard Targets (`rx.Targets`):**
   - Assign each target its own cleaned `TargetId` as `PrescriptionId` and its own total dose as `PrescriptionTotalDose`.
   - If a target's dose is `NaN` or `<= 0`, inherit `minTotalDose`—never overwrite targets that already have a valid positive dose.
3. **Un-leveled Targets (`rx.TargetConstraintsWithoutTargetLevel`):**
   - Export with `StructureType = "Target"`, `PrescriptionTotalDose = minTotalDoseSafeStr`, and cleaned `TargetId` as `PrescriptionId`.
4. **Target DVH & Point/Mean/Max Constraint Mapping (Standard ARIA Constraints):**
   - For Target constraints involving `DvhVolume` or `DvhDose`, override `ConstraintType` to `"Volume"` and map fields as follows:

     | Source Constraint | `ConstraintType` | `Value1` | `Value2` |
     | :--- | :--- | :--- | :--- |
     | `DvhDose` | `"Volume"` | `Volume` | `Dose` |
     | `DvhVolume` | `"Volume"` | `Dose` | `Volume` |

   - For non-DVH `Dose` constraints (`Max` / `Min` / `Mean`), parse `Value1`/`Unit1` as dose and set `VolumeAbsOrRel = "AbsoluteCc"`.
5. **OAR Routing & Relative Dose Anchoring:**
   - In `rx.OrgansAtRisk`, route structures whose IDs start with `PTV`, `CTV`, or `GTV` (case-insensitive) as `StructureType = "Target"` with `PrescriptionId = structureId` and `PrescriptionTotalDose = minTotalDoseSafeStr`.
   - For OAR constraints, populate `PrescriptionId = minTargetRxId` and `PrescriptionTotalDose = minTotalDoseSafeStr` **only** when `IsDoseRelative == "True"`; otherwise leave both empty (`""`).

---

## FreeText Parsing Specification

> All FreeText parsing is **case-insensitive** and **strips all whitespace (`\s+`)** before regex matching.

### 1. Ghost / Empty Constraints & Disallowed Operators

- **Ghost/Empty Constraints:** Ignore constraints whose `ConstraintType` is `None` or `Unspecified`, or whose values are `NaN`/blank (all-blank FreeText fields). If a structure has no valid constraints (`HasAnyNonEmptyConstraint == false`), record `"[StructureId] -> No constraint"`.
- **Greater-Than (`>`) Restriction:** Except for `MVS` candidates (`leftNoSpace` starting with `"mvs"`), no FreeText constraint may contain `">"`. If a non-MVS FreeText constraint contains `">"`, skip writing it to the CSV and append the generic warning:
  ```text
  [StructureId] -> {val1}{unit1} < {val2}{unit2}
  ```

### 2. Type A Patterns (`D`, `V`, `MVS`)

Match `leftNoSpace` against:

```regex
^(D|V|MVS)(\d+(\.\d+)?(-\d+(\.\d+)?)?)(%|cc|cGy|Gy)$
```

Match `rightNoSpace` (with `">"` stripped when prefix is `MVS`) against:

```regex
^(\d+(\.\d+)?(-\d+(\.\d+)?)?)(%|cc|cGy|Gy)$
```

| Prefix | `ConstraintType` | `GreaterLessThan` | Left Operand | Right Operand | Notes |
| :--- | :--- | :--- | :--- | :--- | :--- |
| `MVS` | `"MinVolumeSpared"` | `"Greater"` | Dose or Volume | Volume or Dose | Strip `">"` from right side. Parse dose with `glt = "Less"` and volume with `glt = "Greater"` (support both dose-left/volume-right and volume-left/dose-right). On invalid format (e.g., missing units, `"ALARA"`, invalid chars), skip CSV output and log only the generic warning—no extra `"plz use..."` hint. |
| `V` | `"Volume"` | `"Less"` | Dose (`Gy`, `cGy`, `%`) | Volume (`cc`, `%`) | `VolumeAbsOrRel` = `"Relative"` if right unit is `"%"`, else `"AbsoluteCc"`. |
| `D` | `"Dose"` | `"Less"` | Volume (`cc`, `%`) | Dose (`Gy`, `cGy`, `%`) | `VolumeAbsOrRel` = `"Relative"` if left unit is `"%"`, else `"AbsoluteCc"`. |

- **Relative Dose Flag:** Set `IsDoseRelative = "False"` if either unit is `Gy` or `cGy`; otherwise set `IsDoseRelative = "True"`.

### 3. Type B Patterns (`mean`, `max`)

- Match `leftNoSpace` against:
  ```regex
  ^(mean|max)$
  ```
- Match `rightNoSpace` against:
  ```regex
  ^(\d+(\.\d+)?(-\d+(\.\d+)?)?)(%Rx|%|cGy|Gy)$
  ```
- Treat `%Rx` equivalently to `%` (relative dose unit).
- Set:
  - `ConstraintType` = `"Mean"` or `"Max"`
  - `GreaterLessThan` = `"Less"`
  - `VolumeAbsOrRel` = `"AbsoluteCc"`
  - `IsDoseRelative` = `"False"` for `Gy`/`cGy`, or `"True"` for `%`/`%Rx`

### 4. Range Values (`num1-num2`)

Split range strings on `"-"`, compute `min` and `max` (truncating to 3 decimal places and converting `Gy` to `cGy`), and map according to `glt`:

| `glt` | `Limit` | `Ideal` |
| :--- | :--- | :--- |
| `"Greater"` | `min` | `max` |
| `"Less"` | `max` | `min` |

### 5. Unrecognized FreeText Fallback

For any FreeText constraint that does not match the allowed Type A / Type B patterns or contains disallowed characters, **do not write it to the CSV**; instead append the generic warning to the warning list:

```text
[StructureId] -> {val1}{unit1} < {val2}{unit2}
```

---

## Deduplication & Summary Reporting

### Row & Warning Deduplication

- Maintain a per-prescription `HashSet<string>` keyed by each CSV row's content **after the first comma** (excluding `PriorityLevel`).
- Skip duplicate rows and increment `PriorityLevel` only when a unique row is exported.
- Deduplicate warning strings across all exported prescriptions before displaying them.

### Final Summary `MessageBox`

Display a single `MessageBox` titled **`"Export Summary"`**:

- **Base message:**
  ```text
  Successfully exported {X} prescription(s) to your Documents of this Aria server.
  ```
- **When warnings exist**, append:
  ```text


  Unidentified constraints below:
  <warning lines>
  ```
- **Clinical disclaimer footer (always appended):**
  ```text


  DISCLAIMER: This script is not a certified medical device. The user assumes sole responsibility for independently verifying all exported prescriptions, constraints, and CSV outputs before any clinical use.
  ```