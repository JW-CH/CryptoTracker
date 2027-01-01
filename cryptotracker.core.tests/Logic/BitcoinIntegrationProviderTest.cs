using System.Net;
using cryptotracker.core.Helpers;
using cryptotracker.core.Logic.Integrations;
using cryptotracker.core.Models;
using NBitcoin;

namespace cryptotracker.core.tests.Logic;

[TestFixture]
public class BitcoinIntegrationProviderTest
{
    // Public BIP84 test vector.
    private const string Zpub = "zpub6rFR7y4Q2AijBEqTUquhVz398htDFrtymD9xYYfG1m4wAcvPhXNfE3EfH1r1ADqtfSdVCToUG868RvUUkgDKf31mGDtKsAYz2oz2AGutZYs";
    private const string FirstReceiveAddress = "bc1qcr8te4kr609gcawutmrza0j4xv80jy8z306fyu";
    private const string FirstChangeAddress = "bc1q8c6fshw2dlwun7ekn9qwf37cu2rn755upcp6el";

    [Test]
    public async Task GetBalancesAsync_SumsReceiveAndChangeAddresses()
    {
        var balance = await GetBalance(Zpub, Handler(new()
        {
            [FirstReceiveAddress] = 100_000_000,
            [FirstChangeAddress] = 50_000_000,
        }));

        Assert.That(balance, Is.EqualTo(1.5m));
    }

    [TestCase(0)]
    [TestCase(1)]
    public async Task GetBalancesAsync_FindsAddressesWithinGapLimit(int chain)
    {
        // 19 unused addresses before index 19, and again between 19 and 39.
        var balance = await GetBalance(Zpub, Handler(new()
        {
            [Derive(chain, 19)] = 100_000_000,
            [Derive(chain, 39)] = 200_000_000,
        }));

        Assert.That(balance, Is.EqualTo(3m));
    }

    [Test]
    public async Task GetBalancesAsync_StopsAfterGapLimit()
    {
        var handler = Handler(new() { [Derive(0, 20)] = 100_000_000 });

        var balance = await GetBalance(Zpub, handler);

        Assert.That(balance, Is.Zero);
        Assert.That(handler.Requests, Has.Count.EqualTo(2));
    }

    [Test]
    public async Task GetBalancesAsync_SingleAddress_QueriesOnlyThatAddress()
    {
        var handler = Handler(new() { [FirstReceiveAddress] = 25_000_000 });

        var balance = await GetBalance(FirstReceiveAddress, handler);

        Assert.That(balance, Is.EqualTo(0.25m));
        Assert.That(handler.Requests, Has.Count.EqualTo(1));
    }

    [Test]
    public void GetBalancesAsync_RequestFails_Throws()
    {
        var handler = new FakeHttpMessageHandler(_ => new HttpResponseMessage(HttpStatusCode.TooManyRequests));

        Assert.ThrowsAsync<InvalidOperationException>(() => GetBalance(Zpub, handler));
    }

    private static async Task<decimal> GetBalance(string key, FakeHttpMessageHandler handler)
    {
        var provider = new BitcoinIntegrationProvider(HttpTestHelpers.FactoryFor(handler));
        var source = new CryptoTrackerIntegrationSource { Type = CryptoTrackerIntegrationType.Bitcoin, Key = key };
        return (await provider.GetBalancesAsync(source)).Single().Balance;
    }

    private static string Derive(int chain, int index)
    {
        return ExtPubKey.Parse(BitcoinHelper.ZpubToXpub(Zpub), Network.Main)
            .Derive(new KeyPath($"{chain}/{index}")).PubKey
            .GetAddress(ScriptPubKeyType.Segwit, Network.Main).ToString();
    }

    // Addresses listed in satsByAddress count as used, all others as unused.
    private static FakeHttpMessageHandler Handler(Dictionary<string, long> satsByAddress)
    {
        return new FakeHttpMessageHandler(request =>
        {
            var active = Uri.UnescapeDataString(request.RequestUri!.Query["?active=".Length..]);
            return HttpTestHelpers.JsonResponse(active.Split('|').ToDictionary(
                address => address,
                address => new
                {
                    final_balance = satsByAddress.GetValueOrDefault(address),
                    n_tx = satsByAddress.ContainsKey(address) ? 1 : 0,
                }));
        });
    }
}
