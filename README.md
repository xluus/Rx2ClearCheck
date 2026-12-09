# Rx2ClearCheck (`Rx2ClearCheck`)

A C# Eclipse Scripting API (ESAPI) script for **Varian ARIA / Eclipse v18.1** that exports **Draft** status prescriptions into **ClearCheck-compatible CSV** files saved directly to the ARIA server's `Documents` folder.

## Features

* **Draft Prescription Filtering**: Traverses `Courses -> TreatmentPhases -> Prescriptions` and exports only prescriptions with `Status == Draft` (case-insensitive), ignoring `Approved` and other statuses.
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
├── Rx2ClearCheck.cs                        # Main ESAPI script source code
├── Rx2ClearCheck.csproj                    # Visual Studio project file
├── VMS.TPS.Common.Model.API.dll    # ESAPI v18.1 API assembly reference
├── VMS.TPS.Common.Model.Types.dll  # ESAPI v18.1 Types assembly reference
├── samples/
│   ├── example_template_1.csv      # Sample / template ClearCheck CSV #1
│   └── example_template_2.csv      # Sample / template ClearCheck CSV #2
├── LICENSE                         # MIT License
└── README.md
