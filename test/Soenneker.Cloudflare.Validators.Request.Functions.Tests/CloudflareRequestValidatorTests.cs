using Soenneker.Cloudflare.Validators.Request.Functions.Abstract;
using Soenneker.Tests.HostedUnit;

namespace Soenneker.Cloudflare.Validators.Request.Functions.Tests;

[ClassDataSource<Host>(Shared = SharedType.PerTestSession)]
public sealed class CloudflareRequestValidatorTests : HostedUnitTest
{
    private readonly ICloudflareRequestValidator _validator;

    public CloudflareRequestValidatorTests(Host host) : base(host)
    {
        _validator = Resolve<ICloudflareRequestValidator>(true);
    }

    [Test]
    public async System.Threading.Tasks.Task RejectsEmptyThumbprints()
    {
        await Assert.That(await _validator.Validate("   ")).IsFalse();
        await Assert.That(await _validator.Validate(string.Empty)).IsFalse();
    }
}
