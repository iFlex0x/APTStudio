// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

using System.Diagnostics;
using AptStudio.Core.Assets;
using AptStudio.Core.Export;
using AptStudio.Core.Links;
using AptStudio.Core.Materials;
using AptStudio.Core.Skeletons;
using AptStudio.Desktop.Browser;

namespace AptStudio.Desktop.ArchiveExplorer;

internal sealed record ModelExportOptions(
    ModelExportMode Mode,
    string Path,
    bool Overwrite,
    bool IncludeAuxiliary = false,
    bool ExportTextures = false);

internal sealed class ModelExportController(
    Func<GameSession?> session, CancellationToken lifetime, ExplorerAppearance appearance)
    : ExportCommandController(session, lifetime, "A model export is already running.")
{
    private Func<bool>? _current;
    private ModelExportAuthority? _exportAuthority;
    internal event Action? Finished;

    internal void CancelIfStale()
    {
        if (_current?.Invoke() == false)
        {
            Cancel();
        }
    }

    internal void Cancel() => _exportAuthority?.Cancel();
    internal Task PendingMove => _exportAuthority?.PendingMove ?? Task.CompletedTask;

    internal async Task ExportAsync(
        Form owner, ResearchAssets assets, IReadOnlyList<AssetEntry> rows, Func<bool> isCurrent,
        Action<string>? status = null)
    {
        GameSession game = assets.Game;
        if (!Current() || !TryBeginBatch(out CancellationTokenSource? cancel) || cancel is null)
        {
            return;
        }

        bool finished = false;
        _current = Current;
        ModelExportAuthority authority = _exportAuthority = new(cancel);
        try
        {
            ModelExportOptions? options = Choose(owner, rows);
            if (options is null || !Current())
            {
                return;
            }

            CancellationToken token = cancel.Token;
            token.ThrowIfCancellationRequested();
            Report("Preparing model export…  Esc to cancel");
            bool textured = options.Mode is ModelExportMode.Textured or ModelExportMode.RiggedTextured;
            bool rigged = options.Mode is ModelExportMode.Rigged or ModelExportMode.RiggedTextured;
            bool needsMaterials = textured
                || rows.Any(row => row.ClassHash == AssetClass.Skin);
            Task<MaterialCatalog?> materials = needsMaterials
                ? assets.LoadMaterialsAsync() : Task.FromResult<MaterialCatalog?>(null);
            Task<SkinLinkIndex?> links = (textured || rigged) && rows.Any(row => row.ClassHash == AssetClass.Mesh)
                ? assets.LoadSkinLinksAsync() : Task.FromResult<SkinLinkIndex?>(null);
            Task<SkeletonCatalog?> skeletons = rigged
                ? assets.LoadSkeletonsAsync() : Task.FromResult<SkeletonCatalog?>(null);
            await Task.WhenAll(materials, links, skeletons).WaitAsync(token);
            if (!Current())
            {
                return;
            }

            IProgress<(int Index, ModelExportProgress State)> progress =
                new Progress<(int Index, ModelExportProgress State)>(update =>
            {
                if (!finished && Current() && !token.IsCancellationRequested)
                {
                    string phase = update.State.Phase switch
                    {
                        "preparing" => $"Preparing part {update.State.Completed + 1}/{update.State.Total}",
                        "parts" => $"Encoding part {update.State.Completed}/{update.State.Total}",
                        "writing" => "Writing GLB",
                        _ => "Resolving model dependencies",
                    };
                    Report($"{phase}  ·  model {update.Index:N0}/{rows.Count:N0}  ·  Esc to cancel");
                }
            });
            ModelExportJob job = new(game, await materials, await links, await skeletons);
            long lastProgress = 0;
            ModelExportSummary summary = await Task.Run(() => job.Run(
                rows, options.Mode, options.Path, options.Overwrite,
                options.IncludeAuxiliary, options.ExportTextures,
                (index, state) =>
                {
                    long now = Stopwatch.GetTimestamp();
                    if (Stopwatch.GetElapsedTime(lastProgress, now) >= TimeSpan.FromMilliseconds(60))
                    {
                        lastProgress = now;
                        progress.Report((index, state));
                    }
                }, token, authority), token);
            finished = true;
            if (Current())
            {
                Publish(owner, summary, Report);
            }
        }
        catch (OperationCanceledException) when (cancel.IsCancellationRequested || game.IsDisposed)
        {
            if (Current())
            {
                Report("Model export cancelled before writing any files.");
            }
        }
        catch (Exception error) when (IsExpectedFailure(error))
        {
            if (Current())
            {
                Report($"Model export failed: {error.Message}");
            }
        }
        finally
        {
            finished = true;
            _current = null;
            _exportAuthority = null;
            EndBatch(cancel);
            Finished?.Invoke();
        }

        bool Current() => !owner.IsDisposed && IsSameSession(game, CurrentSession) && isCurrent();
        void Report(string text)
        {
            if (status is null)
            {
                ReportStatus(text);
            }
            else
            {
                status(text);
            }
        }
    }

    private ModelExportOptions? Choose(Form owner, IReadOnlyList<AssetEntry> rows)
    {
        int meshes = rows.Count(row => row.ClassHash == AssetClass.Mesh);
        int skins = rows.Count - meshes;
        string source = rows.Count == 1
            ? $"{(meshes == 1 ? "Standalone mesh" : "Complete composite skin")}  ·  0x{rows[0].NameHash:X16}"
            : $"{meshes:N0} standalone meshes, {skins:N0} complete composite skins";
        using Form dialog = CreateDialog("Export GLB", new Size(500, 230));
        using ComboBox mode = new()
        {
            Left = 16, Top = 44, Width = 468, DropDownStyle = ComboBoxStyle.DropDownList,
            AccessibleName = "Export mode",
        };
        mode.Items.AddRange(["Geometry only", "Textured", "Rigged", "Rigged and textured"]);
        mode.SelectedIndex = 0;
        Label description = new() { Left = 16, Top = 76, Width = 468, Height = 36 };
        CheckBox auxiliary = new()
        {
            Text = "Include auxiliary effect geometry",
            Left = 16, Top = 116, Width = 300, AutoSize = true,
            AccessibleName = "Include auxiliary effect geometry",
        };
        CheckBox textures = new()
        {
            Text = "Save separate material texture files",
            Left = 16, Top = 140, Width = 340, AutoSize = true,
            AccessibleName = "Save separate material texture files",
        };
        mode.SelectedIndexChanged += (_, _) => DescribeMode();
        DescribeMode();
        Button next = new() { Text = "Next…", DialogResult = DialogResult.OK, Left = 316, Top = 186, Width = 80 };
        Button cancel = new()
        {
            Text = "Cancel", DialogResult = DialogResult.Cancel, Left = 404, Top = 186, Width = 80,
        };
        dialog.Controls.AddRange(
            [new Label { Text = source, Left = 16, Top = 16, AutoSize = true }, mode, description,
                auxiliary, textures, next, cancel]);
        dialog.AcceptButton = next;
        dialog.CancelButton = cancel;
        appearance.Apply(dialog);
        appearance.Apply(mode);
        appearance.Apply(description);
        appearance.Apply(auxiliary);
        appearance.Apply(textures);
        appearance.Apply(next);
        appearance.Apply(cancel);
        if (dialog.ShowDialog(owner) != DialogResult.OK)
        {
            return null;
        }

        ModelExportMode selected = mode.SelectedIndex switch
        {
            1 => ModelExportMode.Textured,
            2 => ModelExportMode.Rigged,
            3 => ModelExportMode.RiggedTextured,
            _ => ModelExportMode.GeometryOnly,
        };
        bool exportTextures = textures.Checked
            && selected is ModelExportMode.Textured or ModelExportMode.RiggedTextured;
        if (rows.Count > 1)
        {
            using FolderBrowserDialog folder = new()
            {
                Description = "Export models to a folder. Existing files are kept.",
                UseDescriptionForTitle = true,
            };
            return folder.ShowDialog(owner) == DialogResult.OK
                ? new ModelExportOptions(
                    selected, folder.SelectedPath, false,
                    IncludeAuxiliary: auxiliary.Checked,
                    ExportTextures: exportTextures)
                : null;
        }

        using SaveFileDialog file = new()
        {
            Title = "Export GLB", Filter = "glTF binary (*.glb)|*.glb",
            DefaultExt = "glb", AddExtension = true, OverwritePrompt = false,
            FileName = ModelExportJob.FileName(rows[0]),
        };
        if (file.ShowDialog(owner) != DialogResult.OK)
        {
            return null;
        }

        bool overwrite = File.Exists(file.FileName);
        if (overwrite && MessageBox.Show(owner, $"Replace {Path.GetFileName(file.FileName)}?",
            "Export GLB", MessageBoxButtons.YesNo, MessageBoxIcon.Warning, MessageBoxDefaultButton.Button2)
            != DialogResult.Yes)
        {
            return null;
        }

        return new ModelExportOptions(
            selected, file.FileName, overwrite,
            IncludeAuxiliary: auxiliary.Checked,
            ExportTextures: exportTextures);

        void DescribeMode()
        {
            description.Text = mode.SelectedIndex switch
            {
                1 => "UVs, PBR materials, normal/roughness maps and full-resolution base color. "
                    + "Auxiliary effect overlays are excluded unless requested.",
                2 => "Requires an authoritative skeleton and skin weights. "
                    + "Auxiliary effect overlays are excluded unless requested.",
                3 => "Requires an authoritative rig. Includes PBR materials and textures; "
                    + "auxiliary effect overlays are excluded unless requested.",
                _ => "Positions, triangles, normals and tangents. No materials or rig.",
            };
            textures.Enabled = mode.SelectedIndex is 1 or 3;
        }
    }

    private void Publish(Form owner, ModelExportSummary summary, Action<string> status)
    {
        int complete = summary.Items.Count(item => item.Complete);
        int partial = summary.Items.Count(item => item.File is not null && !item.Complete);
        int failed = summary.Items.Count - complete - partial;
        string text = $"{complete:N0} complete, {partial:N0} partial, {failed:N0} failed";
        if (summary.Cancelled)
        {
            text += $", {summary.Total - summary.Items.Count:N0} cancelled";
        }

        status($"Model export: {text}.");
        using Form dialog = CreateDialog("Model export results", new Size(610, 330));
        var lines = summary.CatalogDiagnostics.Concat(summary.Items.Select(item =>
        {
            string source = $"{item.Entry.ArchivePath}@0x{item.Entry.Row.BodyOffset:X}";
            string headline = item.File is { } file
                ? $"{(item.Complete ? "Complete" : "Partial")}: {item.Path} · "
                  + $"{file.Parts:N0} parts, {file.Triangles:N0} triangles, {file.Textures:N0} textures, {file.Joints:N0} joints"
                : $"Failed: {ModelExportJob.FileName(item.Entry)}"
                  + (item.Path is null ? "" : $" → {item.Path}");
            return string.Join(Environment.NewLine, item.Diagnostics.Prepend(source).Prepend(headline));
        }));
        string details = string.Join(Environment.NewLine + Environment.NewLine, lines);
        TextBox results = new()
        {
            Left = 16, Top = 46, Width = 578, Height = 232, Multiline = true,
            ReadOnly = true, ScrollBars = ScrollBars.Both, Text = details, AccessibleName = "Export details",
        };
        Button close = new() { Text = "Close", DialogResult = DialogResult.OK, Left = 514, Top = 290, Width = 80 };
        dialog.Controls.AddRange([new Label { Text = text, Left = 16, Top = 16, AutoSize = true }, results, close]);
        dialog.AcceptButton = close;
        dialog.CancelButton = close;
        appearance.Apply(dialog);
        appearance.Apply(results);
        appearance.Apply(close);
        dialog.ShowDialog(owner);
    }

    private static Form CreateDialog(string title, Size size) => new()
    {
        Text = title, ClientSize = size, StartPosition = FormStartPosition.CenterParent,
        FormBorderStyle = FormBorderStyle.FixedDialog, MaximizeBox = false, MinimizeBox = false,
        ShowInTaskbar = false, AutoScaleMode = AutoScaleMode.Dpi, AutoScaleDimensions = new SizeF(96, 96),
    };
}
