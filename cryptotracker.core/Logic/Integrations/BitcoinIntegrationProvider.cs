using System.Text.Json;
using cryptotracker.core.Helpers;
using cryptotracker.core.Interfaces;
using cryptotracker.core.Models;
using cryptotracker.database.Models;
using NBitcoin;

namespace cryptotracker.core.Logic.Integrations;

public class BitcoinIntegrationProvider : IIntegrationProvider
{
    // Number of consecutive unused addresses after which a chain counts as fully scanned (BIP44).
    private const int GapLimit = 20;

    // 0 = receiving addresses, 1 = change addresses.
    private static readonly uint[] AddressChains = [0, 1];

    private readonly IHttpClientFactory _httpClientFactory;

    public BitcoinIntegrationProvider(IHttpClientFactory httpClientFactory)
    {
        _httpClientFactory = httpClientFactory;
    }

    public CryptoTrackerIntegrationType Type => CryptoTrackerIntegrationType.Bitcoin;

    public async Task<IEnumerable<BalanceResult>> GetBalancesAsync(CryptoTrackerIntegrationSource source)
    {
        var input = source.Key;

        if (input.StartsWith("xpub", StringComparison.OrdinalIgnoreCase) || input.StartsWith("zpub", StringComparison.OrdinalIgnoreCase))
        {
            string xpub = input;

            if (input.StartsWith("zpub", StringComparison.OrdinalIgnoreCase))
            {
                xpub = BitcoinHelper.ZpubToXpub(input);
            }

            ExtPubKey extPubKey = ExtPubKey.Parse(xpub, Network.Main);

            decimal totalBalance = 0;
            foreach (var chain in AddressChains)
            {
                totalBalance += await GetChainBalanceAsync(extPubKey.Derive(chain));
            }

            return new List<BalanceResult> { new BalanceResult { Symbol = "BTC", Balance = totalBalance, AssetType = AssetType.Crypto } };
        }
        else
        {
            var result = (await GetAddressBalancesAsync([input])).Single();
            return new List<BalanceResult> { new BalanceResult { Symbol = "BTC", Balance = result.balance, AssetType = AssetType.Crypto } };
        }
    }

    private async Task<decimal> GetChainBalanceAsync(ExtPubKey chainKey)
    {
        decimal balance = 0;
        uint nextIndex = 0;
        int unusedInARow = 0;

        while (unusedInARow < GapLimit)
        {
            // Only request what is still missing to reach the gap limit.
            var addresses = Enumerable.Range(0, GapLimit - unusedInARow)
                .Select(offset => chainKey.Derive(nextIndex + (uint)offset).PubKey
                    .GetAddress(ScriptPubKeyType.Segwit, Network.Main).ToString())
                .ToList();
            nextIndex += (uint)addresses.Count;

            foreach (var result in await GetAddressBalancesAsync(addresses))
            {
                balance += result.balance;
                unusedInARow = result.transactions > 0 ? 0 : unusedInARow + 1;
            }
        }

        return balance;
    }

    // Returns one entry per address, in the order of the given addresses.
    private async Task<List<(decimal balance, int transactions)>> GetAddressBalancesAsync(IReadOnlyList<string> addresses)
    {
        using var client = _httpClientFactory.CreateClient();

        string apiUrl = $"https://blockchain.info/balance?active={Uri.EscapeDataString(string.Join('|', addresses))}";
        using var response = await client.GetAsync(apiUrl);

        if (!response.IsSuccessStatusCode)
        {
            throw new InvalidOperationException($"Failed to fetch balance for {addresses.Count} address(es) starting at {addresses[0]}: {response.StatusCode}");
        }

        using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());

        return addresses.Select(address =>
        {
            var property = document.RootElement.GetProperty(address);
            var sats = property.GetProperty("final_balance").GetDecimal();
            return (BitcoinHelper.GetBitcoinFromSats(sats), property.GetProperty("n_tx").GetInt32());
        }).ToList();
    }
}
