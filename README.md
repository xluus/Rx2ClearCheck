# Rx2ClearCheck (`Rx2ClearCheck`)

A C# Eclipse Scripting API (ESAPI) script for **Varian ARIA / Eclipse v18.1** that exports **Draft** and **Approved** status prescriptions into **ClearCheck-compatible CSV** files saved directly to the ARIA server's `Documents` folder.

## Features

* **Draft & Approved Prescription Filtering + Multi-Select UI**:
  * Traverses `Courses -> TreatmentPhases -> Prescriptions` and includes prescriptions with `Status == Draft` or `Status == Approved` (case-insensitive), excluding `History` / `Retired` / `Superseded` revisions.
  * When more than one eligible prescription exists, displays a WPF selection dialog listing `Course ID | Rx Name | Status | Dose / Fractions` with all prescriptions checked by default, plus **Select All** / **Deselect All** controls.
  * Uses `{PatientId}_{RxName}_ClearCheck.csv` by default, automatically appending `_{CourseId}_{Status}` (and a numeric suffix if still needed) when multiple selected prescriptions share the same name.
* **Unit Normalization & Precision**: Converts `Gy` to `cGy` (`* 100`), uses `CultureInfo.InvariantCulture` (dot decimal separator), guards against `NaN`, and retains up to 3 decimal places (`Math.Truncate(val * 1000.0) / 1000.0` formatted as `0.###`).
* **Structure Naming & Bilateral Splitting**:
  * Splits OARs matching both `kidney` and `each` (case-insensitive) into `Kidney_L` and `Kidney_R`.
  * Splits OARs matching both `parotid` and `each` (case-insensitive) into `Parotid_L` and `Parotid_R`.
  * Replaces whitespace sequences (`\s+`) in structure IDs with underscores `_` (e.g., `Kidney R` -> `Kidney_R`).
* **Target Dose & Relative Dose Anchoring**:
  * Finds the lowest positive total dose among `rx.Targets` to anchor relative OAR dose constraints and un-leveled targets (`rx.TargetConstraintsWithoutTargetLevel`).
  * Keeps each target's own prescribed dose when defined, and overrides DVH target curve constraints to `Volume` with properly mapped dose/volume limits.
* **FreeText Constraint Parsing & Warning Summary**:
  * Supports `D`/`V`/`MVS` (`<Type><num><unit1> < <num><unit2>`) and `mean`/`max` (`<Type> < <num><unit>`, including `%Rx` treated equivalently to `%`), as well as numeric ranges (`min-max`).
  * Skips invalid/unrecognized FreeText or empty/ghost constraints from CSV export so the CSV remains importable, and consolidates all warnings into a single summary `MessageBox` at the end.
* **Row Deduplication**: Deduplicates exported CSV rows (excluding `PriorityLevel`) per prescription.

## Repository Structure

```text
.
├── Rx2ClearCheck.cs                # Main ESAPI script source code
├── Rx2ClearCheck.csproj            # Visual Studio project file (.NET 4.8, x64, outputs Rx2ClearCheck_AllRx.esapi.dll)
├── example_template_1.csv          # Sample / template ClearCheck CSV #1
├── example_template_2.csv          # Sample / template ClearCheck CSV #2
├── example_template_3.csv          # Sample / template ClearCheck CSV #3
├── AGENTS.md                       # AI coding agent instructions & technical specification
├── LICENSE                         # MIT License
└── README.md
```

## Clinical & Legal Disclaimer

> [!WARNING]
> **Not a Certified Medical Device — Independent Clinical Verification Required**

This script is provided **"AS IS"**, without warranty of any kind, express or implied, including but not limited to the warranties of merchantability, fitness for a particular purpose, or non-infringement.

- **Regulatory Status:** This software is **not** FDA-cleared, CE-marked, or certified as a medical device by any regulatory authority, and is not affiliated with, endorsed by, or supported by Varian Medical Systems or Radformation.
- **Clinical Responsibility:** Any individual, clinician, medical physicist, or institution who downloads, compiles, modifies, deploys, or uses this script assumes **sole and full responsibility** for software commissioning, clinical validation, quality assurance (QA), and independent verification of all exported prescriptions, dose/volume constraints, unit conversions, and ClearCheck CSV outputs prior to any clinical use.
- **Limitation of Liability:** In no event shall the author(s) or contributors be held liable for any clinical errors, treatment discrepancies, adverse clinical outcomes, patient harm, data loss, or damages of any kind arising from the use or misuse of this script or its outputs.
