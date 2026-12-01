using System.Runtime.InteropServices;
using PredatorLite.Core.Models;
using PredatorLite.Platform.Windows.SystemIntegration;

namespace PredatorLite.Tests;

public sealed class ServiceInspectorTests
{
    [Theory]
    [InlineData("AcerServiceSvc", true, false)]
    [InlineData("AASSvc", true, false)]
    [InlineData("AcerLightingService", true, false)]
    [InlineData("AcerQAAgentSvis", true, false)]
    [InlineData("AcerCCAgentSvis", true, false)]
    [InlineData("ASMSvc", true, false)]
    [InlineData("AcerDIAgentSvis", false, true)]
    [InlineData("AcerDeviceEnablingServiceV2", false, true)]
    [InlineData("PredatorService", false, true)]
    [InlineData("Spooler", false, false)]
    public void ServiceClassificationMatchesRequiredAndManagedConflictSets(
        string serviceName,
        bool expectedRequired,
        bool expectedConflict)
    {
        Assert.Equal(expectedRequired, ServiceInspector.IsRequiredService(serviceName));
        Assert.Equal(expectedConflict, ServiceInspector.IsManagedConflictService(serviceName));
    }

    [Fact]
    public void RequiredAndManagedConflictListsAreDisjointAndExact()
    {
        Assert.Equal(
            [
                "AcerServiceSvc",
                "AASSvc",
                "AcerLightingService",
                "AcerQAAgentSvis",
                "AcerCCAgentSvis",
                "ASMSvc"
            ],
            ServiceInspector.RequiredServiceNames.ToArray());
        Assert.Equal(
            [
                "AcerDIAgentSvis",
                "AcerDeviceEnablingServiceV2",
                "PredatorService"
            ],
            ServiceInspector.ManagedConflictServiceNames.ToArray());
        Assert.Empty(ServiceInspector.RequiredServiceNames.Intersect(
            ServiceInspector.ManagedConflictServiceNames,
            StringComparer.OrdinalIgnoreCase));
    }

    [Theory]
    [InlineData(
        "\"C:\\Program Files\\Acer\\AASSvc\\AcerCentralService.exe\" -k netsvcs",
        "C:\\Program Files\\Acer\\AASSvc\\AcerCentralService.exe")]
    [InlineData(
        "\"C:\\Program Files\\Acer\\Care Center\\AcerCCAgent.exe\"",
        "C:\\Program Files\\Acer\\Care Center\\AcerCCAgent.exe")]
    [InlineData(
        "C:\\Program Files\\Acer\\PredatorSense\\PredatorSense.exe --background",
        "C:\\Program Files\\Acer\\PredatorSense\\PredatorSense.exe")]
    [InlineData(@"C:\Acer\AcerService.exe", @"C:\Acer\AcerService.exe")]
    [InlineData(
        @"%SystemRoot%\System32\svchost.exe -k netsvcs",
        @"%SystemRoot%\System32\svchost.exe")]
    [InlineData(
        @"C:\Program Files\Tool.exe.d\Service.exe /run",
        @"C:\Program Files\Tool.exe.d\Service.exe")]
    public void ExtractExecutablePathHandlesQuotedPathsWithSpacesAndArguments(
        string pathName,
        string expectedPath)
    {
        Assert.Equal(expectedPath, ServiceInspector.ExtractExecutablePath(pathName));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("\"\"")]
    [InlineData("\"   \"")]
    [InlineData("\"unterminated")]
    [InlineData("not-an-executable --argument")]
    public void ExtractExecutablePathRejectsInvalidPaths(string? pathName)
    {
        Assert.Null(ServiceInspector.ExtractExecutablePath(pathName));
    }

    [Fact]
    public void ResolveFileVersionReadsVersionFromQuotedExecutableWithArguments()
    {
        string cmdPath = Path.Combine(Environment.SystemDirectory, "cmd.exe");
        string quotedCommandLine = $"\"{cmdPath}\" /c echo test";

        string? fileVersion = ServiceInspector.ResolveFileVersion(quotedCommandLine);

        Assert.False(string.IsNullOrWhiteSpace(fileVersion));
        Assert.Null(ServiceInspector.ResolveFileVersion("\"C:\\NonExistent\\MissingService.exe\""));
    }

    [Fact]
    public void CreateServiceInfoPopulatesFileVersionPathNameAndClassification()
    {
        const string quotedPath = "\"C:\\Program Files\\Acer\\AASSvc\\AcerCentralService.exe\" --service";
        string? observedExecutablePath = null;

        ManagedServiceInfo info = ServiceInspector.CreateServiceInfo(
            name: "AASSvc",
            displayName: "Acer Agent Service",
            status: "Running",
            startMode: "Auto",
            pathName: quotedPath,
            fileVersionReader: path =>
            {
                observedExecutablePath = path;
                return "5.2.1000.1";
            });

        Assert.Equal(@"C:\Program Files\Acer\AASSvc\AcerCentralService.exe", observedExecutablePath);
        Assert.True(info.IsRequired);
        Assert.False(info.IsManagedConflict);
        Assert.Equal("5.2.1000.1", info.FileVersion);
        Assert.Equal(quotedPath, info.PathName);
    }

    [Fact]
    public void CareCenterServiceIsClassifiedAsRequiredAndNotConflict()
    {
        ManagedServiceInfo info = ServiceInspector.CreateServiceInfo(
            name: "AcerCCAgentSvis",
            displayName: "Acer Care Center Agent",
            status: "Running",
            startMode: "Auto",
            pathName: "\"C:\\Program Files\\Acer\\Care Center\\AcerCCAgent.exe\"",
            fileVersionReader: static _ => "4.0.3054.0");

        Assert.True(info.IsRequired);
        Assert.False(info.IsManagedConflict);
        Assert.Equal("4.0.3054.0", info.FileVersion);
    }

    [Theory]
    [InlineData(1u, "Stopped")]
    [InlineData(2u, "Start Pending")]
    [InlineData(3u, "Stop Pending")]
    [InlineData(4u, "Running")]
    [InlineData(5u, "Continue Pending")]
    [InlineData(6u, "Pause Pending")]
    [InlineData(7u, "Paused")]
    [InlineData(0u, "Unknown")]
    [InlineData(99u, "Unknown")]
    public void FormatServiceStateMapsWin32StatesToExpectedStrings(
        uint currentState,
        string expectedStatus)
    {
        Assert.Equal(expectedStatus, ServiceInspector.FormatServiceState(currentState));
    }

    [Theory]
    [InlineData(0u, "Boot")]
    [InlineData(1u, "System")]
    [InlineData(2u, "Auto")]
    [InlineData(3u, "Manual")]
    [InlineData(4u, "Disabled")]
    [InlineData(99u, "Unknown")]
    public void FormatStartModeMapsWin32StartTypesToExpectedStrings(
        uint startType,
        string expectedStartMode)
    {
        Assert.Equal(expectedStartMode, ServiceInspector.FormatStartMode(startType));
    }

    [Fact]
    public void ServiceStatusProcessStructSizeMatchesWin32Abi()
    {
        Assert.Equal(
            (int)ServiceInspector.ServiceStatusProcessSize,
            Marshal.SizeOf<ServiceInspector.ServiceStatusProcess>());
    }

    [Fact]
    public void ReadReturnsExactNineManagedServicesInConfiguredOrder()
    {
        IReadOnlyList<ManagedServiceInfo> services = ServiceInspector.Read();
        string[] expectedNames = ServiceInspector.RequiredServiceNames
            .Concat(ServiceInspector.ManagedConflictServiceNames)
            .ToArray();

        Assert.Equal(expectedNames, services.Select(service => service.Name).ToArray());
        foreach (ManagedServiceInfo service in services)
        {
            Assert.False(string.IsNullOrWhiteSpace(service.DisplayName));
            Assert.False(string.IsNullOrWhiteSpace(service.Status));
            Assert.False(string.IsNullOrWhiteSpace(service.StartMode));
            Assert.Equal(ServiceInspector.IsRequiredService(service.Name), service.IsRequired);
            Assert.Equal(ServiceInspector.IsManagedConflictService(service.Name), service.IsManagedConflict);
        }
    }
}
