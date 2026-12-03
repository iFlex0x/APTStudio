// Copyright (c) 2026 iFlex0x
// SPDX-License-Identifier: GPL-3.0-or-later

namespace AptStudio.Desktop.Tests;

// Process-level characterization for the CLI boundary. Every supported command,
// the usage contract, argument validation order, established exit codes and a
// partial-success path are exercised against synthetic installs.
public sealed class CliCommandContractTests
{
    private static readonly string[] UsageLines =
    [
        "usage:",
        "  aptstudio scan <gameRoot>",
        "  aptstudio list <gameRoot> [--rebuild]",
        "  aptstudio assets <gameRoot>",
        "  aptstudio mesh <gameRoot> <nameHash>",
        "  aptstudio materials <gameRoot> [--rebuild]",
        "  aptstudio material <gameRoot> <nameHash>",
        "  aptstudio skins <gameRoot>",
        "  aptstudio skin <gameRoot> <nameHash>",
        "  aptstudio animation <gameRoot> <nameHash>",
        "  aptstudio animclip <gameRoot> <nameHash> [frame]",
        "  aptstudio skeletons <gameRoot> [--rebuild]",
        "  aptstudio skeleton <gameRoot> <nameHash>",
        "  aptstudio audio <gameRoot>",
        "  aptstudio links <gameRoot>",
        "  aptstudio skelbind <gameRoot>",
        "  aptstudio pose <gameRoot> <skinHash> <boneHash> <degrees> [x|y|z]",
        "  aptstudio audioconvert <gameRoot> <pack> <mediaId> <output.ogg>",
        "  aptstudio export <gameRoot> <nameHash> <outputPath>",
    ];

    public static TheoryData<string, int, string?, string?> EmptyInstallCommands =>
        new()
        {
            { "scan|GAME", 0, "files: 0, parsed: 0, failed: 0", null },
            { "list|GAME", 0, "textures: 0", null },
            { "assets|GAME", 0, "assets: 0", null },
            { "mesh|GAME|1111", 1, null, "no Mesh_Z row named 0x0000000000001111." },
            { "materials|GAME", 0, "materials: 0", null },
            { "material|GAME|1111", 1, null, "no Material_Z row named 0x0000000000001111." },
            { "skins|GAME", 0, "skins: 0 rows", null },
            { "skin|GAME|1111", 1, null, "no Skin_Z row named 0x0000000000001111." },
            { "animation|GAME|1111", 1, null, "no Animation_Z row named 0x0000000000001111." },
            { "animclip|GAME|1111", 1, null, "no Animation_Z row named 0x0000000000001111." },
            { "skeletons|GAME", 0, "skeletons: 0 objects", null },
            { "skeleton|GAME|1111", 1, null, "no Skel_Z object named 0x0000000000001111." },
            { "audio|GAME", 1, null, "SOUNDBANKS was not found in the game folder." },
            { "links|GAME", 0, "skins: 0 bodies", null },
            { "skelbind|GAME", 0, "skin skeletons: 0 bodies", null },
            { "pose|GAME|1111|2222|30", 1, null, "no Skin_Z row named 0x0000000000001111." },
            { "audioconvert|GAME|MUS|1|OUT", 1, null, "SOUNDBANKS was not found in the game folder." },
            { "export|GAME|1111|OUT", 1, null, "texture 0x0000000000001111 not found" },
        };

    public static TheoryData<string> MalformedCommands =>
        new()
        {
            "unknown",
            "scan",
            "scan|GAME|extra",
            "list|GAME|--bogus",
            "list|GAME|--rebuild|extra",
            "assets|GAME|extra",
            "mesh|GAME",
            "materials|GAME|--bogus",
            "materials|GAME|--rebuild|extra",
            "material|GAME",
            "skins|GAME|extra",
            "skin|GAME",
            "animation|GAME",
            "animclip|GAME|1111|3|4",
            "skeletons|GAME|--bogus",
            "skeletons|GAME|--rebuild|extra",
            "skeleton|GAME",
            "audio|GAME|extra",
            "links|GAME|extra",
            "skelbind|GAME|extra",
            "pose|GAME|1|2",
            "export|GAME|1111",
            "audioconvert|GAME|MUS|1",
        };

    public static TheoryData<string, string> InvalidArguments =>
        new()
        {
            { "material|MISSING|zz", "'zz' is not a 64-bit hex hash." },
            { "skin|MISSING|zz", "'zz' is not a 64-bit hex hash." },
            { "animation|MISSING|zz", "'zz' is not a 64-bit hex hash." },
            { "animclip|MISSING|zz", "'zz' is not a 64-bit hex hash." },
            { "skeleton|MISSING|zz", "'zz' is not a 64-bit hex hash." },
            { "mesh|MISSING|zz", "'zz' is not a 64-bit hex hash." },
            { "animclip|MISSING|1111|nope", "'nope' is not a frame number." },
            { "pose|MISSING|1111|2222|nope", "'nope' is not an angle." },
            { "pose|MISSING|1111|2222|NaN", "angle must be finite." },
            { "pose|MISSING|1111|2222|30|w", "axis 'w' is not x, y, or z." },
            { "audioconvert|MISSING|MUS|100000000|OUT", "'100000000' is not a 32-bit media id." },
            { "export|MISSING|zz|OUT", "invalid texture hash 'zz'" },
        };

    [Fact]
    public void NoArgumentsWriteTheExactUsageContract()
    {
        WithFolder(work =>
        {
            (int code, string output, string error) = ProcessTestRunner.RunCli(work);

            AssertUsage(code, output, error);
        });
    }

    [Theory]
    [MemberData(nameof(MalformedCommands))]
    public void MalformedCommandLinesWriteUsageAndExitOne(string specification)
    {
        WithSyntheticGame((game, work) =>
        {
            (int code, string output, string error) = Run(work, game, specification);

            AssertUsage(code, output, error);
            Assert.Contains("scan <gameRoot>", error, StringComparison.Ordinal);
            Assert.Contains("export <gameRoot> <nameHash> <outputPath>", error, StringComparison.Ordinal);
        });
    }

    [Theory]
    [MemberData(nameof(EmptyInstallCommands))]
    public void SupportedCommandsKeepTheirEstablishedExitAndOutput(
        string specification,
        int expectedCode,
        string? expectedOutput,
        string? expectedError)
    {
        WithSyntheticGame((game, work) =>
        {
            (int code, string output, string error) = Run(work, game, specification);

            Assert.Equal(expectedCode, code);
            if (expectedOutput is not null)
            {
                Assert.Contains(expectedOutput, output, StringComparison.Ordinal);
            }

            if (expectedError is not null)
            {
                Assert.Contains(expectedError, error, StringComparison.Ordinal);
            }
        });
    }

    [Theory]
    [MemberData(nameof(InvalidArguments))]
    public void InvalidArgumentsAreRejectedBeforeGameDetection(
        string specification,
        string expectedError)
    {
        WithFolder(work =>
        {
            string[] args = Specification(
                specification, Path.Combine(work, "missing"), work);
            (int code, string output, string error) = ProcessTestRunner.RunCli(work, args);

            Assert.Equal(1, code);
            Assert.Equal(string.Empty, output);
            Assert.Contains(expectedError, error, StringComparison.Ordinal);
            Assert.DoesNotContain("Folder not found", error, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void MissingAndRequiemRootsExitOneWithTheirMessages()
    {
        WithFolder(work =>
        {
            (int missingCode, _, string missingError) = ProcessTestRunner.RunCli(
                work, "assets", Path.Combine(work, "missing"));
            Assert.Equal(1, missingCode);
            Assert.Contains("Folder not found.", missingError, StringComparison.Ordinal);

            string requiem = Path.Combine(work, "requiem");
            Directory.CreateDirectory(requiem);
            File.WriteAllText(Path.Combine(requiem, "APlagueTaleRequiem_x64.exe"), "");
            (int requiemCode, _, string requiemError) = ProcessTestRunner.RunCli(
                work, "assets", requiem);
            Assert.Equal(1, requiemCode);
            Assert.Contains("Requiem is not supported yet.", requiemError, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void OptionalArgumentsAndCaseInsensitiveSpellingsDispatch()
    {
        WithSyntheticGame((game, work) =>
        {
            (int scanCode, string scanOutput, _) = ProcessTestRunner.RunCli(work, "SCAN", game);
            Assert.Equal(0, scanCode);
            Assert.Contains("files: 0", scanOutput, StringComparison.Ordinal);

            (int listCode, string listOutput, _) = ProcessTestRunner.RunCli(
                work, "LiSt", game, "--ReBuIlD");
            Assert.Equal(0, listCode);
            Assert.Contains("textures: 0", listOutput, StringComparison.Ordinal);

            (int clipCode, _, string clipError) = ProcessTestRunner.RunCli(
                work, "animclip", game, "1111", "3");
            Assert.Equal(1, clipCode);
            Assert.Contains("no Animation_Z row", clipError, StringComparison.Ordinal);

            (int poseCode, _, string poseError) = ProcessTestRunner.RunCli(
                work, "pose", game, "1111", "2222", "30", "Y");
            Assert.Equal(1, poseCode);
            Assert.Contains("no Skin_Z row", poseError, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ScanReportsAdvisoryBuildClassification()
    {
        WithSyntheticGame((game, work) =>
        {
            (int code, string output, _) = ProcessTestRunner.RunCli(work, "scan", game);

            Assert.Equal(0, code);
            Assert.StartsWith(
                "build: unknown" + Environment.NewLine, output, StringComparison.Ordinal);
            Assert.Contains("files: 0", output, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void ScanReportsOneBadArchiveAsPartialFailure()
    {
        WithSyntheticGame((game, work) =>
        {
            File.WriteAllBytes(Path.Combine(game, "DATAS", "bad.DPC"), []);
            (int code, string output, string error) = ProcessTestRunner.RunCli(work, "scan", game);

            Assert.Equal(2, code);
            Assert.Contains("bad.DPC", output, StringComparison.Ordinal);
            Assert.Contains("ERROR", output, StringComparison.Ordinal);
            Assert.Contains("files: 1, parsed: 0, failed: 1", output, StringComparison.Ordinal);
            Assert.Contains("outside the file", error, StringComparison.Ordinal);
        });
    }

    [Fact]
    public void AssetsAndExportReportArchiveFailuresAsPartial()
    {
        WithSyntheticGame((game, work) =>
        {
            File.WriteAllBytes(Path.Combine(game, "DATAS", "bad.DPC"), []);

            (int assetsCode, string assetsOutput, string assetsError) =
                ProcessTestRunner.RunCli(work, "assets", game);
            Assert.Equal(2, assetsCode);
            Assert.Contains("failed: 1", assetsOutput, StringComparison.Ordinal);
            Assert.Contains("outside the file", assetsError, StringComparison.Ordinal);

            (int exportCode, _, string exportError) = ProcessTestRunner.RunCli(
                work, "export", game, "1111", Path.Combine(work, "texture.png"));
            Assert.Equal(2, exportCode);
            Assert.Contains("outside the file", exportError, StringComparison.Ordinal);
            Assert.Contains("not found", exportError, StringComparison.Ordinal);
        });
    }

    [Theory]
    [InlineData("assets")]
    [InlineData("list")]
    [InlineData("materials")]
    public void SkippedReparsePointIsDiagnosticButNotAFailure(string command)
    {
        WithSyntheticGame((game, work) =>
        {
            string target = Path.Combine(work, "linked-target");
            Directory.CreateDirectory(target);
            Directory.CreateSymbolicLink(
                Path.Combine(game, "DATAS", "linked"), target);

            (int code, string output, string error) = ProcessTestRunner.RunCli(
                work, command, game);

            Assert.Equal(0, code);
            Assert.Contains("failed: 0", output, StringComparison.Ordinal);
            Assert.Contains("Skipped reparse-point", error, StringComparison.Ordinal);
        });
    }

    private static (int Code, string Output, string Error) Run(
        string work,
        string game,
        string specification)
    {
        string[] args = Specification(specification, game, work);
        return ProcessTestRunner.RunCli(work, args);
    }

    private static string[] Specification(string specification, string missingGame, string work)
    {
        string[] template = specification.Split('|');
        string[] args = new string[template.Length];
        for (int index = 0; index < template.Length; index++)
        {
            args[index] = template[index] switch
            {
                "GAME" => missingGame,
                "MISSING" => missingGame,
                "OUT" => Path.Combine(work, "output.bin"),
                _ => template[index],
            };
        }

        return args;
    }

    private static void AssertUsage(int code, string output, string error)
    {
        Assert.Equal(1, code);
        Assert.Equal(string.Empty, output);
        Assert.Equal(
            string.Join(Environment.NewLine, UsageLines) + Environment.NewLine,
            error);
    }

    private static void WithSyntheticGame(Action<string, string> action)
    {
        WithFolder(root =>
        {
            string game = Path.Combine(root, "game");
            Directory.CreateDirectory(game);
            File.WriteAllText(Path.Combine(game, "Resonance.exe"), "");
            foreach (string folder in new[] { "DATAS", "FONT", "LEVELS" })
            {
                Directory.CreateDirectory(Path.Combine(game, folder));
            }

            string work = Path.Combine(root, "work");
            Directory.CreateDirectory(work);
            action(game, work);
        });
    }

    private static void WithFolder(Action<string> action)
    {
        string folder = Path.Combine(
            Path.GetTempPath(), "aptstudio-cli-contract-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(folder);
        try
        {
            action(folder);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
