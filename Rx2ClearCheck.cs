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

// ==============================================================================
// <copyright file="Rx2ClearCheck.cs" company="">
//     Copyright (c) 2026 Xueyan Lu. All rights reserved.
// </copyright>
// <author>Xueyan Lu</author>
// ==============================================================================
// CLINICAL & LEGAL DISCLAIMER:
//   This script is provided "AS IS", without warranty of any kind, express or
//   implied, including but not limited to the warranties of merchantability,
//   fitness for a particular purpose, or non-infringement.
//
//   NOT A MEDICAL DEVICE: This software is not FDA-cleared, CE-marked, or
//   certified as a medical device by any regulatory authority, and is not
//   endorsed or supported by Varian Medical Systems or Radformation.
//
//   USER RESPONSIBILITY: Any individual, clinician, medical physicist, or
//   institution who downloads, compiles, modifies, deploys, or uses this script
//   assumes sole and full responsibility for commissioning, clinical validation,
//   quality assurance (QA), and independent verification of all exported
//   prescriptions, dose/volume constraints, unit conversions, and ClearCheck CSV
//   outputs prior to any clinical use.
//
//   LIMITATION OF LIABILITY: In no event shall the author(s) or contributors be
//   liable for any clinical errors, treatment discrepancies, patient harm, data
//   loss, or any direct, indirect, incidental, or consequential damages arising
//   from the use or inability to use this script or its outputs.
// ==============================================================================
// <description>
//     Exports Aria Draft and Approved Prescriptions to ClearCheck CSV format.
//     Prompts a multi-select dialog when multiple prescriptions exist.
//     Automatically handles Target/OAR routing, Gy->cGy conversion, and
//     complex FreeText constraint parsing (Dose, Volume, MVS constraints).
// </description>
// <history>
//     v1.0.0.1 - 2026-11-03 - Initial Release.
//     v1.1.0.0 - 2026-12-17 - Support Draft and Approved prescriptions, multi-select WPF dialog, and collision-safe filenames.
// </history>
// ==============================================================================

// TODO: Replace the following version attributes by creating AssemblyInfo.cs. You can do this in the properties of the Visual Studio project.
// --- THESE TAGS BAKE THE INFO INTO THE COMPILED .DLL FILE ---
[assembly: AssemblyTitle("Rx2ClearCheck_AllRx")]
[assembly: AssemblyDescription("Exports Aria Draft and Approved Prescriptions to ClearCheck CSV")]
[assembly: AssemblyConfiguration("")]
[assembly: AssemblyCompany("Xueyan Lu")]
[assembly: AssemblyCopyright("Copyright © 2026 Xueyan Lu (MIT License)")]
[assembly: AssemblyProduct("ESAPI Prescriptions Export")]
[assembly: AssemblyTrademark("")]
[assembly: AssemblyCulture("")]
[assembly: AssemblyVersion("1.1.0.0")]
[assembly: AssemblyFileVersion("1.1.0.0")]
[assembly: AssemblyInformationalVersion("1.1.0")]


namespace VMS.TPS
{
    public class Script
    {
        public void Execute(ScriptContext context)
        {
            try
            {
                if (context.Patient == null)
                {
                    MessageBox.Show("Please open a patient first.");
                    return;
                }

                List<PrescriptionItem> eligiblePrescriptions = new List<PrescriptionItem>();
                foreach (var course in context.Patient.Courses)
                {
                    if (course.TreatmentPhases != null)
                    {
                        foreach (var phase in course.TreatmentPhases)
                        {
                            if (phase.Prescriptions != null)
                            {
                                foreach (var rx in phase.Prescriptions)
                                {
                                    string statusStr = rx.Status.ToString();
                                    if (statusStr.Equals("Draft", StringComparison.OrdinalIgnoreCase) ||
                                        statusStr.Equals("Approved", StringComparison.OrdinalIgnoreCase))
                                    {
                                        string rxName = !string.IsNullOrEmpty(rx.Name) ? rx.Name : rx.Id;
                                        string courseId = course.Id ?? "";
                                        string doseSummary = BuildRxDoseSummary(rx);
                                        eligiblePrescriptions.Add(new PrescriptionItem
                                        {
                                            Prescription = rx,
                                            CourseId = courseId,
                                            RxName = rxName,
                                            Status = statusStr,
                                            DoseSummary = doseSummary
                                        });
                                    }
                                }
                            }
                        }
                    }
                }

                if (eligiblePrescriptions.Count == 0)
                {
                    MessageBox.Show("No Draft or Approved prescriptions found for this patient's courses.");
                    return;
                }

                List<PrescriptionItem> selectedPrescriptions = eligiblePrescriptions;
                if (eligiblePrescriptions.Count > 1)
                {
                    selectedPrescriptions = ShowPrescriptionSelectionDialog(context.Patient.Id, eligiblePrescriptions);
                    if (selectedPrescriptions == null || selectedPrescriptions.Count == 0)
                    {
                        return;
                    }
                }

                Dictionary<string, int> cleanRxNameCounts = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
                foreach (var item in selectedPrescriptions)
                {
                    string cleanName = SanitizeFileName(item.RxName);
                    if (cleanRxNameCounts.ContainsKey(cleanName)) cleanRxNameCounts[cleanName]++;
                    else cleanRxNameCounts[cleanName] = 1;
                }

                HashSet<string> usedBaseFileNames = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
                string cleanPatientId = SanitizeFileName(context.Patient.Id);
                string exportDirectory = Environment.GetFolderPath(Environment.SpecialFolder.MyDocuments);
                int exportedCount = 0;
                List<string> finalGlobalWarnings = new List<string>();

                foreach (var item in selectedPrescriptions)
                {
                    RTPrescription rx = item.Prescription;
                    StringBuilder csv = new StringBuilder();
                    string rxName = item.RxName;
                    List<string> localRxWarnings = new List<string>();

                    RTPrescriptionTarget primaryTarget = null;
                    double minTotalDose = double.MaxValue;
                    string minTargetRxId = "";

                    // Scan all Targets to find the lowest Total Dose and its TargetId
                    if (rx.Targets != null)
                    {
                        foreach (var target in rx.Targets)
                        {
                            double currentDose = -1.0;

                            if (target.DosePerFraction != null && !double.IsNaN(target.DosePerFraction.Dose) && target.DosePerFraction.Dose > 0)
                            {
                                currentDose = target.DosePerFraction.Dose * target.NumberOfFractions;
                                string unitStr = target.DosePerFraction.UnitAsString ?? "";

                                if (unitStr.Replace(" ", "").Equals("Gy", StringComparison.OrdinalIgnoreCase))
                                {
                                    currentDose *= 100.0;
                                }
                            }

                            if (currentDose > 0 && currentDose < minTotalDose)
                            {
                                minTotalDose = currentDose;
                                primaryTarget = target;
                                minTargetRxId = target.TargetId.Trim().Replace(" ", "_");
                            }
                        }
                    }

                    if (minTotalDose == double.MaxValue) minTotalDose = -1.0;

                    string headerTotalDoseStr = "";
                    string headerFractionsStr = "";
                    string headerDosePerFxStr = "";

                    if (primaryTarget != null && primaryTarget.DosePerFraction != null)
                    {
                        double headerTotalDoseRaw = primaryTarget.DosePerFraction.Dose * primaryTarget.NumberOfFractions;
                        double headerFractions = primaryTarget.NumberOfFractions;
                        double headerDosePerFx = primaryTarget.DosePerFraction.Dose;

                        string unitStr = primaryTarget.DosePerFraction.UnitAsString ?? "";
                        if (unitStr.Replace(" ", "").Equals("Gy", StringComparison.OrdinalIgnoreCase))
                        {
                            headerTotalDoseRaw *= 100.0;
                            headerDosePerFx *= 100.0;
                        }

                        if (!double.IsNaN(headerTotalDoseRaw)) headerTotalDoseStr = headerTotalDoseRaw.ToString("0.###", CultureInfo.InvariantCulture);
                        if (!double.IsNaN(headerFractions)) headerFractionsStr = headerFractions.ToString("0.###", CultureInfo.InvariantCulture);
                        if (!double.IsNaN(headerDosePerFx)) headerDosePerFxStr = headerDosePerFx.ToString("0.###", CultureInfo.InvariantCulture);
                    }

                    csv.AppendLine("\"#ConstraintsTemplate\"");
                    csv.AppendLine("\"\"");
                    csv.AppendLine($"\"TemplateName\",\"{rxName}\"");
                    csv.AppendLine("\"IsTemplateActive\",\"True\"");
                    csv.AppendLine("\"IsBedTemplate\",\"False\"");
                    csv.AppendLine("\"IsEqd2Template\",\"False\"");
                    csv.AppendLine("\"TemplateApprovalStatus\",\"Unapproved\"");
                    csv.AppendLine("\"UseEclipsePlanPrescription\",\"False\"");
                    csv.AppendLine($"\"EclipsePlanTotalDose\",\"{headerTotalDoseStr}\"");
                    csv.AppendLine($"\"EclipsePlanNumberOfFractions\",\"{headerFractionsStr}\"");
                    csv.AppendLine($"\"EclipsePlanDosePerFraction\",\"{headerDosePerFxStr}\"");
                    csv.AppendLine("\"EclipsePlanPrescribedPercentage\",\"100\"");
                    csv.AppendLine("\"EclipsePlanNormalizationValue\",\"\"");
                    csv.AppendLine("\"TemplateNotes\",\"\"");
                    csv.AppendLine("\"\"");
                    csv.AppendLine("\"PriorityLevel\",\"StructureId\",\"StructureAliases\",\"StructureIdInPlan\",\"StructureType\",\"PrescriptionId\",\"PrescriptionTotalDose\",\"ConstraintType\",\"GreaterLessThan\",\"DoseIdeal\",\"DoseLimit\",\"IsDoseRelative\",\"VolumeIdeal\",\"VolumeLimit\",\"VolumeAbsOrRel\",\"AlphaBetaRatio\",\"IsGuidelineConditionOnly\",\"IsReportOnly\",\"Comment\",\"JsonBlob\"");

                    int priorityLevel = 1;
                    HashSet<string> uniqueConstraintLines = new HashSet<string>();

                    string minTotalDoseSafeStr = "";
                    if (minTotalDose > 0) minTotalDoseSafeStr = minTotalDose.ToString("0.###", CultureInfo.InvariantCulture);

                    // --- 1. PROCESS TARGETS (Red Box) ---
                    if (rx.Targets != null)
                    {
                        foreach (var target in rx.Targets)
                        {
                            string cleanTargetId = target.TargetId.Trim().Replace(" ", "_");

                            if (!HasAnyNonEmptyConstraint(target.Constraints))
                            {
                                localRxWarnings.Add($"[{cleanTargetId}] -> No constraint");
                                continue;
                            }

                            double targetTotalDose = double.NaN;
                            if (target.DosePerFraction != null && !double.IsNaN(target.DosePerFraction.Dose))
                            {
                                targetTotalDose = target.DosePerFraction.Dose * target.NumberOfFractions;
                                string unitStr = target.DosePerFraction.UnitAsString ?? "";

                                if (unitStr.Replace(" ", "").Equals("Gy", StringComparison.OrdinalIgnoreCase))
                                {
                                    targetTotalDose *= 100.0;
                                }
                            }

                            // Keep target's own dose; only inherit minTotalDose if undefined
                            if (double.IsNaN(targetTotalDose) || targetTotalDose <= 0)
                            {
                                targetTotalDose = minTotalDose;
                            }

                            string rxTotalDoseSafeStr = "";
                            if (!double.IsNaN(targetTotalDose) && targetTotalDose > 0)
                            {
                                rxTotalDoseSafeStr = targetTotalDose.ToString("0.###", CultureInfo.InvariantCulture);
                            }

                            foreach (var constraint in target.Constraints)
                            {
                                string csvLine = ParseConstraintToCsv(constraint, priorityLevel, cleanTargetId, "Target", cleanTargetId, rxTotalDoseSafeStr, minTargetRxId, minTotalDoseSafeStr, ref localRxWarnings);
                                if (!string.IsNullOrEmpty(csvLine))
                                {
                                    string lineContent = csvLine.Substring(csvLine.IndexOf(','));
                                    if (!uniqueConstraintLines.Contains(lineContent))
                                    {
                                        uniqueConstraintLines.Add(lineContent);
                                        csv.AppendLine(csvLine);
                                        priorityLevel++;
                                    }
                                }
                            }
                        }
                    }

                    // --- 2. PROCESS UN-LEVELED TARGETS (Hidden Green Box PTVs) ---
                    if (rx.TargetConstraintsWithoutTargetLevel != null)
                    {
                        foreach (var target in rx.TargetConstraintsWithoutTargetLevel)
                        {
                            string cleanTargetId = target.TargetId.Trim().Replace(" ", "_");

                            if (!HasAnyNonEmptyConstraint(target.Constraints))
                            {
                                localRxWarnings.Add($"[{cleanTargetId}] -> No constraint");
                                continue;
                            }

                            string rxTotalDoseSafeStr = minTotalDoseSafeStr;

                            foreach (var constraint in target.Constraints)
                            {
                                string csvLine = ParseConstraintToCsv(constraint, priorityLevel, cleanTargetId, "Target", cleanTargetId, rxTotalDoseSafeStr, minTargetRxId, minTotalDoseSafeStr, ref localRxWarnings);
                                if (!string.IsNullOrEmpty(csvLine))
                                {
                                    string lineContent = csvLine.Substring(csvLine.IndexOf(','));
                                    if (!uniqueConstraintLines.Contains(lineContent))
                                    {
                                        uniqueConstraintLines.Add(lineContent);
                                        csv.AppendLine(csvLine);
                                        priorityLevel++;
                                    }
                                }
                            }
                        }
                    }

                    // --- 3. PROCESS OARS ---
                    if (rx.OrgansAtRisk != null)
                    {
                        foreach (var oar in rx.OrgansAtRisk)
                        {
                            List<string> structureIds = ParseStructureIds(oar.OrganAtRiskId);

                            foreach (var structureId in structureIds)
                            {
                                if (!HasAnyNonEmptyConstraint(oar.Constraints))
                                {
                                    localRxWarnings.Add($"[{structureId}] -> No constraint");
                                    continue;
                                }

                                string sType = "Oar";
                                string sIdUpper = structureId.ToUpper();

                                string baseRxId = "";
                                string baseRxDose = "";

                                if (sIdUpper.StartsWith("PTV") || sIdUpper.StartsWith("CTV") || sIdUpper.StartsWith("GTV"))
                                {
                                    sType = "Target";
                                    baseRxId = structureId;
                                    baseRxDose = minTotalDoseSafeStr;
                                }

                                foreach (var constraint in oar.Constraints)
                                {
                                    string csvLine = ParseConstraintToCsv(constraint, priorityLevel, structureId, sType, baseRxId, baseRxDose, minTargetRxId, minTotalDoseSafeStr, ref localRxWarnings);

                                    if (!string.IsNullOrEmpty(csvLine))
                                    {
                                        string lineContent = csvLine.Substring(csvLine.IndexOf(','));
                                        if (!uniqueConstraintLines.Contains(lineContent))
                                        {
                                            uniqueConstraintLines.Add(lineContent);
                                            csv.AppendLine(csvLine);
                                            priorityLevel++;
                                        }
                                    }
                                }
                            }
                        }
                    }

                    foreach (var w in localRxWarnings)
                    {
                        if (!finalGlobalWarnings.Contains(w)) finalGlobalWarnings.Add(w);
                    }

                    string cleanRxName = SanitizeFileName(rxName);
                    string baseFileName = $"{cleanPatientId}_{cleanRxName}";

                    if (cleanRxNameCounts[cleanRxName] > 1)
                    {
                        string cleanCourseId = SanitizeFileName(item.CourseId);
                        string cleanStatus = SanitizeFileName(item.Status);
                        baseFileName = $"{cleanPatientId}_{cleanRxName}_{cleanCourseId}_{cleanStatus}";
                    }

                    string uniqueBaseFileName = baseFileName;
                    int duplicateIndex = 2;
                    while (!usedBaseFileNames.Add(uniqueBaseFileName))
                    {
                        uniqueBaseFileName = $"{baseFileName}_{duplicateIndex}";
                        duplicateIndex++;
                    }

                    string filePath = Path.Combine(exportDirectory, $"{uniqueBaseFileName}_ClearCheck.csv");
                    File.WriteAllText(filePath, csv.ToString());
                    exportedCount++;
                }

                string msg = $"Successfully exported {exportedCount} prescription(s) to your Documents of this Aria server.";

                if (finalGlobalWarnings.Count > 0)
                {
                    msg += "\n\nUnidentified constraints below:\n" + string.Join("\n", finalGlobalWarnings);
                }

                msg += "\n\nDISCLAIMER: This script is not a certified medical device. The user assumes sole responsibility for independently verifying all exported prescriptions, constraints, and CSV outputs before any clinical use.";

                MessageBox.Show(msg, "Export Summary");
            }
            catch (Exception ex)
            {
                MessageBox.Show($"CRASH REPORT: An unexpected error occurred.\n\n{ex.Message}\n\n{ex.StackTrace}", "Script Error");
            }
        }

        // --- Selection Dialog & Helper Models ---

        private class PrescriptionItem
        {
            public RTPrescription Prescription { get; set; }
            public string CourseId { get; set; }
            public string RxName { get; set; }
            public string Status { get; set; }
            public string DoseSummary { get; set; }

            public string DisplayLabel => $"{CourseId} | {RxName} | {Status} | {DoseSummary}";
        }

        private string SanitizeFileName(string name)
        {
            if (string.IsNullOrEmpty(name)) return "";
            return string.Join("_", name.Split(Path.GetInvalidFileNameChars()));
        }

        private string BuildRxDoseSummary(RTPrescription rx)
        {
            if (rx == null || rx.Targets == null) return "No target dose";

            double minDose = double.MaxValue;
            double maxDose = -1.0;
            int? fractions = null;

            foreach (var target in rx.Targets)
            {
                if (target.DosePerFraction != null && !double.IsNaN(target.DosePerFraction.Dose) && target.DosePerFraction.Dose > 0)
                {
                    double totalDose = target.DosePerFraction.Dose * target.NumberOfFractions;
                    string unitStr = target.DosePerFraction.UnitAsString ?? "";
                    if (unitStr.Replace(" ", "").Equals("Gy", StringComparison.OrdinalIgnoreCase))
                    {
                        totalDose *= 100.0;
                    }

                    if (totalDose > 0)
                    {
                        if (totalDose < minDose) minDose = totalDose;
                        if (totalDose > maxDose) maxDose = totalDose;
                        if (!fractions.HasValue && target.NumberOfFractions > 0)
                        {
                            fractions = target.NumberOfFractions;
                        }
                    }
                }
            }

            if (maxDose <= 0) return "No target dose";

            string minStr = (Math.Truncate(minDose * 1000.0) / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
            string maxStr = (Math.Truncate(maxDose * 1000.0) / 1000.0).ToString("0.###", CultureInfo.InvariantCulture);
            string dosePart = Math.Abs(maxDose - minDose) < 1e-6 ? $"{maxStr} cGy" : $"{minStr}-{maxStr} cGy";

            if (fractions.HasValue)
            {
                return $"{dosePart} / {fractions.Value} fx";
            }

            return dosePart;
        }

        private List<PrescriptionItem> ShowPrescriptionSelectionDialog(string patientId, List<PrescriptionItem> items)
        {
            Window dialog = new Window
            {
                Title = "Rx2ClearCheck — Select Prescriptions to Export",
                Width = 680,
                MinWidth = 520,
                MinHeight = 300,
                MaxHeight = 620,
                SizeToContent = SizeToContent.Height,
                WindowStartupLocation = WindowStartupLocation.CenterScreen,
                ResizeMode = ResizeMode.CanResize,
                Background = Brushes.White
            };

            Grid rootGrid = new Grid { Margin = new Thickness(16) };
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            rootGrid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            TextBlock headerText = new TextBlock
            {
                Text = $"Patient {patientId}: {items.Count} Draft/Approved prescriptions found. Select which prescription(s) to export:",
                TextWrapping = TextWrapping.Wrap,
                FontWeight = FontWeights.SemiBold,
                FontSize = 13,
                Margin = new Thickness(0, 0, 0, 12)
            };
            Grid.SetRow(headerText, 0);
            rootGrid.Children.Add(headerText);

            Border listBorder = new Border
            {
                BorderBrush = new SolidColorBrush(Color.FromRgb(208, 215, 222)),
                BorderThickness = new Thickness(1),
                CornerRadius = new CornerRadius(4),
                Padding = new Thickness(8),
                MaxHeight = 400
            };

            ScrollViewer scrollViewer = new ScrollViewer
            {
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                HorizontalScrollBarVisibility = ScrollBarVisibility.Auto
            };

            StackPanel checkBoxPanel = new StackPanel();
            List<CheckBox> checkBoxes = new List<CheckBox>();

            foreach (var item in items)
            {
                CheckBox cb = new CheckBox
                {
                    Content = new TextBlock { Text = item.DisplayLabel },
                    Tag = item,
                    IsChecked = true,
                    Margin = new Thickness(4, 5, 4, 5),
                    FontSize = 13,
                    VerticalContentAlignment = VerticalAlignment.Center
                };
                checkBoxes.Add(cb);
                checkBoxPanel.Children.Add(cb);
            }

            scrollViewer.Content = checkBoxPanel;
            listBorder.Child = scrollViewer;
            Grid.SetRow(listBorder, 1);
            rootGrid.Children.Add(listBorder);

            DockPanel buttonBar = new DockPanel
            {
                Margin = new Thickness(0, 14, 0, 0),
                LastChildFill = false
            };

            StackPanel leftButtons = new StackPanel { Orientation = Orientation.Horizontal };
            Button selectAllBtn = new Button
            {
                Content = "Select All",
                Padding = new Thickness(12, 6, 12, 6),
                Margin = new Thickness(0, 0, 8, 0)
            };
            selectAllBtn.Click += (s, e) =>
            {
                foreach (var cb in checkBoxes) cb.IsChecked = true;
            };

            Button deselectAllBtn = new Button
            {
                Content = "Deselect All",
                Padding = new Thickness(12, 6, 12, 6)
            };
            deselectAllBtn.Click += (s, e) =>
            {
                foreach (var cb in checkBoxes) cb.IsChecked = false;
            };

            leftButtons.Children.Add(selectAllBtn);
            leftButtons.Children.Add(deselectAllBtn);
            DockPanel.SetDock(leftButtons, Dock.Left);
            buttonBar.Children.Add(leftButtons);

            StackPanel rightButtons = new StackPanel { Orientation = Orientation.Horizontal };
            List<PrescriptionItem> result = null;

            Button exportBtn = new Button
            {
                Content = "Export",
                Padding = new Thickness(18, 6, 18, 6),
                Margin = new Thickness(0, 0, 8, 0),
                IsDefault = true
            };
            exportBtn.Click += (s, e) =>
            {
                List<PrescriptionItem> chosen = checkBoxes
                    .Where(cb => cb.IsChecked == true)
                    .Select(cb => (PrescriptionItem)cb.Tag)
                    .ToList();

                if (chosen.Count == 0)
                {
                    MessageBox.Show(dialog, "Please select at least one prescription to export.", "No Prescription Selected", MessageBoxButton.OK, MessageBoxImage.Information);
                    return;
                }

                result = chosen;
                dialog.DialogResult = true;
                dialog.Close();
            };

            Button cancelBtn = new Button
            {
                Content = "Cancel",
                Padding = new Thickness(14, 6, 14, 6),
                IsCancel = true
            };

            rightButtons.Children.Add(exportBtn);
            rightButtons.Children.Add(cancelBtn);
            DockPanel.SetDock(rightButtons, Dock.Right);
            buttonBar.Children.Add(rightButtons);

            Grid.SetRow(buttonBar, 2);
            rootGrid.Children.Add(buttonBar);

            dialog.Content = rootGrid;
            bool? dialogResult = dialog.ShowDialog();
            return dialogResult == true ? result : null;
        }

        // --- Helper Methods ---

        private bool HasAnyNonEmptyConstraint(IEnumerable<RTPrescriptionConstraint> constraints)
        {
            if (constraints == null || !constraints.Any()) return false;

            int validCount = 0;
            foreach (var c in constraints)
            {
                string origType = c.ConstraintType.ToString();

                if (origType.Equals("None", StringComparison.OrdinalIgnoreCase) ||
                    origType.Equals("Unspecified", StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                string v1 = c.Value1?.ToString() ?? "";
                string v2 = c.Value2?.ToString() ?? "";
                string u1 = c.Unit1 ?? "";
                string u2 = c.Unit2 ?? "";

                if (v1.Equals("NaN", StringComparison.OrdinalIgnoreCase)) v1 = "";
                if (v2.Equals("NaN", StringComparison.OrdinalIgnoreCase)) v2 = "";

                if (origType.Equals("FreeText", StringComparison.OrdinalIgnoreCase))
                {
                    if (!string.IsNullOrWhiteSpace(v1) || !string.IsNullOrWhiteSpace(v2) ||
                        !string.IsNullOrWhiteSpace(u1) || !string.IsNullOrWhiteSpace(u2))
                    {
                        validCount++;
                    }
                }
                else
                {
                    if (!string.IsNullOrWhiteSpace(v1) || !string.IsNullOrWhiteSpace(v2))
                    {
                        validCount++;
                    }
                }
            }

            return validCount > 0;
        }

        private List<string> ParseStructureIds(string originalId)
        {
            List<string> ids = new List<string>();
            if (string.IsNullOrWhiteSpace(originalId)) return ids;

            string cleanId = originalId.Trim();
            bool hasEach = cleanId.IndexOf("each", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isKidney = cleanId.IndexOf("kidney", StringComparison.OrdinalIgnoreCase) >= 0;
            bool isParotid = cleanId.IndexOf("parotid", StringComparison.OrdinalIgnoreCase) >= 0;

            if (isKidney && hasEach)
            {
                ids.Add("Kidney_L");
                ids.Add("Kidney_R");
            }
            else if (isParotid && hasEach)
            {
                ids.Add("Parotid_L");
                ids.Add("Parotid_R");
            }
            else
            {
                ids.Add(Regex.Replace(cleanId, @"\s+", "_"));
            }
            return ids;
        }

        private void ParseStandardDose(string val, string unit, out string limit, out string isRelative)
        {
            limit = "";
            isRelative = "False";
            if (string.IsNullOrWhiteSpace(val)) return;

            string safeUnit = (unit ?? "").Replace(" ", "");

            if (safeUnit.Equals("%", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(safeUnit))
                isRelative = "True";

            bool isGy = safeUnit.Equals("Gy", StringComparison.OrdinalIgnoreCase);

            string cleanVal = Regex.Replace(val, @"[^0-9\.]", "");
            if (double.TryParse(cleanVal, NumberStyles.Any, CultureInfo.InvariantCulture, out double numericVal))
            {
                numericVal = Math.Truncate(numericVal * 1000.0) / 1000.0;
                if (isGy) numericVal *= 100.0;
                limit = numericVal.ToString("0.###", CultureInfo.InvariantCulture);
            }
        }

        private void ParseStandardVolume(string val, string unit, out string limit, out string isRelative)
        {
            limit = "";
            isRelative = "AbsoluteCc";
            if (string.IsNullOrWhiteSpace(val)) return;

            string safeUnit = (unit ?? "").Replace(" ", "");

            if (safeUnit.Equals("%", StringComparison.OrdinalIgnoreCase) || string.IsNullOrWhiteSpace(safeUnit))
                isRelative = "Relative";

            string cleanVal = Regex.Replace(val, @"[^0-9\.]", "");
            if (double.TryParse(cleanVal, NumberStyles.Any, CultureInfo.InvariantCulture, out double numericVal))
            {
                numericVal = Math.Truncate(numericVal * 1000.0) / 1000.0;
                limit = numericVal.ToString("0.###", CultureInfo.InvariantCulture);
            }
        }

        private string ParseConstraintToCsv(RTPrescriptionConstraint constraint, int priority, string structureId, string structureType, string baseRxId, string baseRxDose, string minTargetRxId, string minTotalDoseSafeStr, ref List<string> warnings)
        {
            string origType = constraint.ConstraintType.ToString();

            string val1 = constraint.Value1?.ToString() ?? "";
            if (val1.Equals("NaN", StringComparison.OrdinalIgnoreCase)) val1 = "";

            string val2 = constraint.Value2?.ToString() ?? "";
            if (val2.Equals("NaN", StringComparison.OrdinalIgnoreCase)) val2 = "";

            string unit1 = constraint.Unit1 ?? "";
            string unit2 = constraint.Unit2 ?? "";

            if (origType.Equals("FreeText", StringComparison.OrdinalIgnoreCase))
            {
                if (string.IsNullOrWhiteSpace(val1) && string.IsNullOrWhiteSpace(val2) &&
                    string.IsNullOrWhiteSpace(unit1) && string.IsNullOrWhiteSpace(unit2))
                {
                    return string.Empty;
                }
            }

            // ==========================================
            // BRANCH 1: STANDARD ARIA CONSTRAINTS
            // ==========================================
            if (!origType.Equals("FreeText", StringComparison.OrdinalIgnoreCase))
            {
                string constraintType = "";
                string greaterLessThan = "Less";
                string doseLimit = "";
                string isDoseRelative = "False";
                string volumeLimit = "";
                string volumeAbsOrRel = "AbsoluteCc";

                if (origType.Contains("Minimum")) greaterLessThan = "Greater";
                else if (origType.Contains("Maximum")) greaterLessThan = "Less";

                if (structureType.Equals("Target", StringComparison.OrdinalIgnoreCase) &&
                    (origType.Contains("DvhVolume") || origType.Contains("DvhDose")))
                {
                    constraintType = "Volume";

                    if (origType.Contains("DvhDose"))
                    {
                        ParseStandardVolume(val1, unit1, out volumeLimit, out volumeAbsOrRel);
                        ParseStandardDose(val2, unit2, out doseLimit, out isDoseRelative);
                    }
                    else
                    {
                        ParseStandardDose(val1, unit1, out doseLimit, out isDoseRelative);
                        ParseStandardVolume(val2, unit2, out volumeLimit, out volumeAbsOrRel);
                    }
                    if (string.IsNullOrEmpty(doseLimit) || string.IsNullOrEmpty(volumeLimit)) return string.Empty;
                }
                else
                {
                    if (origType.Contains("DvhVolume"))
                    {
                        constraintType = "Volume";
                        ParseStandardDose(val1, unit1, out doseLimit, out isDoseRelative);
                        ParseStandardVolume(val2, unit2, out volumeLimit, out volumeAbsOrRel);
                        if (string.IsNullOrEmpty(doseLimit) || string.IsNullOrEmpty(volumeLimit)) return string.Empty;
                    }
                    else if (origType.Contains("DvhDose"))
                    {
                        constraintType = "Dose";
                        ParseStandardVolume(val1, unit1, out volumeLimit, out volumeAbsOrRel);
                        ParseStandardDose(val2, unit2, out doseLimit, out isDoseRelative);
                        if (string.IsNullOrEmpty(doseLimit) || string.IsNullOrEmpty(volumeLimit)) return string.Empty;
                    }
                    else if (origType.Contains("Dose") && !origType.Contains("Dvh"))
                    {
                        constraintType = "Max";
                        if (origType.Contains("Minimum")) constraintType = "Min";
                        if (origType.Contains("Mean")) constraintType = "Mean";

                        ParseStandardDose(val1, unit1, out doseLimit, out isDoseRelative);
                        volumeAbsOrRel = "AbsoluteCc";
                        if (string.IsNullOrEmpty(doseLimit)) return string.Empty;
                    }
                    else
                    {
                        return string.Empty;
                    }
                }

                string stdRxId = baseRxId;
                string stdRxDose = baseRxDose;
                if (structureType.Equals("Oar", StringComparison.OrdinalIgnoreCase))
                {
                    if (isDoseRelative.Equals("True", StringComparison.OrdinalIgnoreCase))
                    {
                        stdRxId = minTargetRxId;
                        stdRxDose = minTotalDoseSafeStr;
                    }
                    else
                    {
                        stdRxId = "";
                        stdRxDose = "";
                    }
                }

                return $"\"{priority}\",\"{structureId}\",\"\",\"{structureId}\",\"{structureType}\",\"{stdRxId}\",\"{stdRxDose}\",\"{constraintType}\",\"{greaterLessThan}\",\"\",\"{doseLimit}\",\"{isDoseRelative}\",\"\",\"{volumeLimit}\",\"{volumeAbsOrRel}\",\"\",\"False\",\"False\",\"\",\"\"";
            }

            // ==========================================
            // BRANCH 2: FREETEXT CONSTRAINTS (Strict Rule 6a & 6b)
            // ==========================================
            string rawInputFull = $"{val1}{unit1} < {val2}{unit2}";
            string warningFormatted = $"[{structureId}] -> {rawInputFull}";

            // Strip null spaces
            string leftNoSpace = Regex.Replace(val1 + unit1, @"\s+", "");
            string rightNoSpace = Regex.Replace(val2 + unit2, @"\s+", "");

            // Only MVS is allowed to contain '>'
            bool isMvsCandidate = leftNoSpace.StartsWith("mvs", StringComparison.OrdinalIgnoreCase);
            if (!isMvsCandidate && (leftNoSpace.Contains(">") || rightNoSpace.Contains(">")))
            {
                warnings.Add(warningFormatted);
                return string.Empty;
            }

            string ftConstraintType = "";
            string ftGreaterLessThan = "Less";
            string ftDoseIdeal = "";
            string ftDoseLimit = "";
            string ftIsDoseRelative = "False";
            string ftVolumeIdeal = "";
            string ftVolumeLimit = "";
            string ftVolumeAbsOrRel = "AbsoluteCc";

            // Pattern A Left: ^(D|V|MVS)(\d+(\.\d+)?(-\d+(\.\d+)?)?)(%|cc|cGy|Gy)$
            Match matchTypeALeft = Regex.Match(leftNoSpace, @"^(?<type>D|V|MVS)(?<num1>\d+(?:\.\d+)?(?:-\d+(?:\.\d+)?)?)(?<unit1>%|cc|cGy|Gy)$", RegexOptions.IgnoreCase);

            // Pattern B Left: ^(mean|max)$
            Match matchTypeBLeft = Regex.Match(leftNoSpace, @"^(?<type>mean|max)$", RegexOptions.IgnoreCase);

            if (matchTypeALeft.Success)
            {
                string typeStr = matchTypeALeft.Groups["type"].Value.ToUpperInvariant();
                string num1Str = matchTypeALeft.Groups["num1"].Value;
                string u1Str = matchTypeALeft.Groups["unit1"].Value;

                // Ignore '>' sign for MVS constraints
                string cleanedRightForA = typeStr == "MVS" ? rightNoSpace.Replace(">", "") : rightNoSpace;

                Match matchTypeARight = Regex.Match(cleanedRightForA, @"^(?<num2>\d+(?:\.\d+)?(?:-\d+(?:\.\d+)?)?)(?<unit2>%|cc|cGy|Gy)$", RegexOptions.IgnoreCase);
                if (!matchTypeARight.Success)
                {
                    warnings.Add(warningFormatted);
                    return string.Empty;
                }

                string num2Str = matchTypeARight.Groups["num2"].Value;
                string u2Str = matchTypeARight.Groups["unit2"].Value;

                bool u1IsDoseUnit = IsDoseUnit(u1Str);     // Gy, cGy, %
                bool u1IsVolUnit = IsVolumeUnit(u1Str);    // cc, %
                bool u2IsDoseUnit = IsDoseUnit(u2Str);     // Gy, cGy, %
                bool u2IsVolUnit = IsVolumeUnit(u2Str);    // cc, %

                if (typeStr == "V")
                {
                    // V: Left must be Dose (Gy, cGy, %), Right must be Volume (cc, %)
                    if (!u1IsDoseUnit || !u2IsVolUnit)
                    {
                        warnings.Add(warningFormatted);
                        return string.Empty;
                    }

                    ftConstraintType = "Volume";
                    ftGreaterLessThan = "Less";

                    if (!ParseRangeNumbers(num1Str, u1Str, "Less", out ftDoseIdeal, out ftDoseLimit) ||
                        !ParseRangeNumbers(num2Str, u2Str, "Less", out ftVolumeIdeal, out ftVolumeLimit))
                    {
                        warnings.Add(warningFormatted);
                        return string.Empty;
                    }

                    ftVolumeAbsOrRel = u2Str.Equals("%", StringComparison.OrdinalIgnoreCase) ? "Relative" : "AbsoluteCc";
                }
                else if (typeStr == "D")
                {
                    // D: Left must be Volume (cc, %), Right must be Dose (Gy, cGy, %)
                    if (!u1IsVolUnit || !u2IsDoseUnit)
                    {
                        warnings.Add(warningFormatted);
                        return string.Empty;
                    }

                    ftConstraintType = "Dose";
                    ftGreaterLessThan = "Less";

                    if (!ParseRangeNumbers(num1Str, u1Str, "Less", out ftVolumeIdeal, out ftVolumeLimit) ||
                        !ParseRangeNumbers(num2Str, u2Str, "Less", out ftDoseIdeal, out ftDoseLimit))
                    {
                        warnings.Add(warningFormatted);
                        return string.Empty;
                    }

                    ftVolumeAbsOrRel = u1Str.Equals("%", StringComparison.OrdinalIgnoreCase) ? "Relative" : "AbsoluteCc";
                }
                else if (typeStr == "MVS")
                {
                    ftConstraintType = "MinVolumeSpared";
                    ftGreaterLessThan = "Greater";

                    // Standard MVS: Left = Dose, Right = Volume
                    if (u1IsDoseUnit && u2IsVolUnit)
                    {
                        if (!ParseRangeNumbers(num1Str, u1Str, "Less", out ftDoseIdeal, out ftDoseLimit) ||
                            !ParseRangeNumbers(num2Str, u2Str, "Greater", out ftVolumeIdeal, out ftVolumeLimit))
                        {
                            warnings.Add(warningFormatted);
                            return string.Empty;
                        }

                        ftVolumeAbsOrRel = u2Str.Equals("%", StringComparison.OrdinalIgnoreCase) ? "Relative" : "AbsoluteCc";
                    }
                    // Swapped MVS: Left = Volume, Right = Dose
                    else if (u1IsVolUnit && u2IsDoseUnit)
                    {
                        if (!ParseRangeNumbers(num1Str, u1Str, "Greater", out ftVolumeIdeal, out ftVolumeLimit) ||
                            !ParseRangeNumbers(num2Str, u2Str, "Less", out ftDoseIdeal, out ftDoseLimit))
                        {
                            warnings.Add(warningFormatted);
                            return string.Empty;
                        }

                        ftVolumeAbsOrRel = u1Str.Equals("%", StringComparison.OrdinalIgnoreCase) ? "Relative" : "AbsoluteCc";
                    }
                    else
                    {
                        warnings.Add(warningFormatted);
                        return string.Empty;
                    }
                }

                // Rule 6 Relative Dose check: if neither unit1 nor unit2 is cGy or Gy, it is relative dose
                bool hasAbsDoseUnit = IsGyOrCGy(u1Str) || IsGyOrCGy(u2Str);
                ftIsDoseRelative = hasAbsDoseUnit ? "False" : "True";
            }
            else if (matchTypeBLeft.Success)
            {
                string typeStr = matchTypeBLeft.Groups["type"].Value.ToLowerInvariant();

                // Pattern B Right: ^(\d+(\.\d+)?(-\d+(\.\d+)?)?)(%Rx|%|cGy|Gy)$
                Match matchTypeBRight = Regex.Match(rightNoSpace, @"^(?<num>\d+(?:\.\d+)?(?:-\d+(?:\.\d+)?)?)(?<unit>%Rx|%|cGy|Gy)$", RegexOptions.IgnoreCase);
                if (!matchTypeBRight.Success)
                {
                    warnings.Add(warningFormatted);
                    return string.Empty;
                }

                string numStr = matchTypeBRight.Groups["num"].Value;
                string uStr = matchTypeBRight.Groups["unit"].Value;

                ftConstraintType = typeStr == "mean" ? "Mean" : "Max";
                ftGreaterLessThan = "Less";
                ftVolumeAbsOrRel = "AbsoluteCc";

                if (!ParseRangeNumbers(numStr, uStr, "Less", out ftDoseIdeal, out ftDoseLimit))
                {
                    warnings.Add(warningFormatted);
                    return string.Empty;
                }

                // Rule 6 Relative Dose check: if unit is not cGy or Gy, it is relative dose
                bool hasAbsDoseUnit = IsGyOrCGy(uStr);
                ftIsDoseRelative = hasAbsDoseUnit ? "False" : "True";
            }
            else
            {
                warnings.Add(warningFormatted);
                return string.Empty;
            }

            // Link OAR relative dose rows to the lowest prescribed target dose
            string finalRxId = baseRxId;
            string finalRxDose = baseRxDose;

            if (structureType.Equals("Oar", StringComparison.OrdinalIgnoreCase))
            {
                if (ftIsDoseRelative.Equals("True", StringComparison.OrdinalIgnoreCase))
                {
                    finalRxId = minTargetRxId;
                    finalRxDose = minTotalDoseSafeStr;
                }
                else
                {
                    finalRxId = "";
                    finalRxDose = "";
                }
            }

            return $"\"{priority}\",\"{structureId}\",\"\",\"{structureId}\",\"{structureType}\",\"{finalRxId}\",\"{finalRxDose}\",\"{ftConstraintType}\",\"{ftGreaterLessThan}\",\"{ftDoseIdeal}\",\"{ftDoseLimit}\",\"{ftIsDoseRelative}\",\"{ftVolumeIdeal}\",\"{ftVolumeLimit}\",\"{ftVolumeAbsOrRel}\",\"\",\"False\",\"False\",\"\",\"\"";
        }

        private bool IsGyOrCGy(string unit)
        {
            return unit.Equals("Gy", StringComparison.OrdinalIgnoreCase) ||
                   unit.Equals("cGy", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsDoseUnit(string unit)
        {
            return IsGyOrCGy(unit) || unit.Equals("%", StringComparison.OrdinalIgnoreCase);
        }

        private bool IsVolumeUnit(string unit)
        {
            return unit.Equals("cc", StringComparison.OrdinalIgnoreCase) ||
                   unit.Equals("%", StringComparison.OrdinalIgnoreCase);
        }

        private bool ParseRangeNumbers(string numPart, string unitPart, string glt, out string ideal, out string limit)
        {
            ideal = "";
            limit = "";

            bool isGy = unitPart.Equals("Gy", StringComparison.OrdinalIgnoreCase);
            string[] parts = numPart.Split(new[] { '-' }, StringSplitOptions.RemoveEmptyEntries);

            if (parts.Length == 1)
            {
                if (double.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out double singleVal))
                {
                    singleVal = Math.Truncate(singleVal * 1000.0) / 1000.0;
                    if (isGy) singleVal *= 100.0;
                    limit = singleVal.ToString("0.###", CultureInfo.InvariantCulture);
                    return true;
                }
            }
            else if (parts.Length == 2)
            {
                if (double.TryParse(parts[0], NumberStyles.Any, CultureInfo.InvariantCulture, out double rangeVal1) &&
                    double.TryParse(parts[1], NumberStyles.Any, CultureInfo.InvariantCulture, out double rangeVal2))
                {
                    rangeVal1 = Math.Truncate(rangeVal1 * 1000.0) / 1000.0;
                    rangeVal2 = Math.Truncate(rangeVal2 * 1000.0) / 1000.0;

                    if (isGy)
                    {
                        rangeVal1 *= 100.0;
                        rangeVal2 *= 100.0;
                    }

                    double min = Math.Min(rangeVal1, rangeVal2);
                    double max = Math.Max(rangeVal1, rangeVal2);

                    if (glt == "Greater")
                    {
                        limit = min.ToString("0.###", CultureInfo.InvariantCulture);
                        ideal = max.ToString("0.###", CultureInfo.InvariantCulture);
                    }
                    else
                    {
                        limit = max.ToString("0.###", CultureInfo.InvariantCulture);
                        ideal = min.ToString("0.###", CultureInfo.InvariantCulture);
                    }
                    return true;
                }
            }

            return false;
        }
    }
}
