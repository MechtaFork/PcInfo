using System.Management;
using System.Runtime.InteropServices;
using PcInfo.Core.Sources;

namespace PcInfo.Platform;

/// <summary>
/// Настоящий WMI/CIM. Отказ в доступе, несуществующий класс и тайм-аут приходят
/// состоянием ответа, исключения наружу не выходят.
/// </summary>
public sealed class WmiSource : IWmiSource
{
    public TimeSpan Timeout { get; init; } = TimeSpan.FromSeconds(20);

    public WmiResult Query(string ns, string className)
    {
        try
        {
            var scope = new ManagementScope(ns);
            var options = new System.Management.EnumerationOptions { Timeout = Timeout, ReturnImmediately = true, Rewindable = false };
            using var searcher = new ManagementObjectSearcher(scope, new ObjectQuery("SELECT * FROM " + className), options);
            var rows = new List<WmiRow>();
            using var results = searcher.Get();
            foreach (var o in results)
            {
                using (o)
                {
                    var values = new List<KeyValuePair<string, object?>>();
                    foreach (var p in o.Properties)
                        values.Add(new KeyValuePair<string, object?>(p.Name, p.Value));
                    rows.Add(new WmiRow(values));
                }
            }
            return WmiResult.Ok(rows);
        }
        catch (ManagementException e)
        {
            return WmiResult.Fail(Classify(e.ErrorCode), e.ErrorCode.ToString());
        }
        catch (UnauthorizedAccessException e)
        {
            return WmiResult.Fail(SourceStatus.AccessDenied, e.Message);
        }
        catch (COMException e)
        {
            return WmiResult.Fail(ClassifyHr(e.HResult), $"0x{e.HResult:X8}");
        }
        catch (Exception e)
        {
            return WmiResult.Fail(SourceStatus.Error, e.GetType().Name);
        }
    }

    internal static SourceStatus Classify(ManagementStatus code) => code switch
    {
        ManagementStatus.AccessDenied or ManagementStatus.PrivilegeNotHeld => SourceStatus.AccessDenied,
        ManagementStatus.InvalidClass or ManagementStatus.InvalidNamespace or ManagementStatus.NotFound
            or ManagementStatus.NotSupported or ManagementStatus.ProviderLoadFailure => SourceStatus.NotAvailable,
        _ => SourceStatus.Error,
    };

    internal static SourceStatus ClassifyHr(int hr) => unchecked((uint)hr) switch
    {
        0x80070005 or 0x80041003 => SourceStatus.AccessDenied,
        0x8004100E or 0x80041010 or 0x80041002 => SourceStatus.NotAvailable,
        _ => SourceStatus.Error,
    };
}
