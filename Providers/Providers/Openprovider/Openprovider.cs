#nullable enable
using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Http;
using System.Net.Http.Headers;
using System.Text;
using System.Text.Json;
using System.Threading.Tasks;
using Providers.Dto;
using Providers.Providers.Openprovider.Dto;

namespace Providers
{
    public class Openprovider : IRegistryProvider
    {
        private static readonly HttpClient HttpClient = new()
        {
            Timeout = TimeSpan.FromSeconds(30)
        };

        private static readonly JsonSerializerOptions JsonOptions = new()
        {
            PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
            PropertyNameCaseInsensitive = true
        };

        private readonly string _baseUrl;
        private readonly string _username;
        private readonly string _password;

        public Openprovider(string url, string username, string password)
        {
            _baseUrl = NormalizeBaseUrl(url);
            _username = username ?? throw new ArgumentNullException(nameof(username));
            _password = password ?? throw new ArgumentNullException(nameof(password));
        }

        public ProviderResponse CheckConnection()
        {
            try
            {
                Sync(LoginAsync);
                return new ProviderResponse
                {
                    Success = true
                };
            }
            catch (Exception e)
            {
                return new ProviderResponse
                {
                    Success = false,
                    Error = e.Message
                };
            }
        }

        public bool DomainExists(DomainData domainData)
        {
            if (!TryValidateDomain(domainData, out _))
            {
                return false;
            }

            try
            {
                return Sync(async () =>
                {
                    await AuthorizedAsync(LoginAsync, token => GetDomainAsync(token, domainData));
                    return true;
                });
            }
            catch (Exception)
            {
                return false;
            }
        }

        public RegistryDomainInfo GetDomainInfo(DomainData domainData)
        {
            if (!TryValidateDomain(domainData, out var validationError))
            {
                return ErrorInfo(validationError);
            }

            try
            {
                return Sync(async () =>
                {
                    var domain = await AuthorizedAsync(LoginAsync, token => GetDomainAsync(token, domainData));

                    var info = new RegistryDomainInfo
                    {
                        Name = FormatDomain(domain.Domain.Name, domain.Domain.Extension),
                        NameServers = (domain.NameServers ?? new List<Nameserver>())
                            .Select(nameserver => nameserver.Name)
                            .Where(name => !string.IsNullOrWhiteSpace(name))
                            .Select(name => name!)
                            .ToList(),
                        RegistryDnsSecs = (domain.DnssecKeys ?? new List<DnssecKey>())
                            .Select(key => new RegistryDnsSec
                            {
                                Algo = key.Alg.ToString(),
                                Flag = key.Flags.ToString(),
                                Key = key.PubKey
                            })
                            .ToList()
                    };

                    if (!string.Equals(domain.Status, "ACT", StringComparison.OrdinalIgnoreCase))
                    {
                        info.Error = $"Domain is found but is not active (Domain Status = {domain.Status})";
                    }

                    return info;
                });
            }
            catch (Exception e)
            {
                return ErrorInfo(e.Message);
            }
        }

        public ProviderResponse Sign(DomainData domainData, string flag, string algo, string pubKey, string keyTag)
        {
            if (!TryValidateDomain(domainData, out var validationError))
            {
                return new ProviderResponse
                {
                    Success = false,
                    Error = validationError
                };
            }

            if (string.IsNullOrWhiteSpace(flag) || string.IsNullOrWhiteSpace(algo) || string.IsNullOrWhiteSpace(pubKey))
            {
                return new ProviderResponse
                {
                    Success = false,
                    Error = "DNSSEC flag, algorithm and public key are required."
                };
            }

            try
            {
                return Sync(async () =>
                {
                    return await AuthorizedAsync(LoginAsync, async token =>
                    {
                        var domain = await GetDomainAsync(token, domainData);
                        EnsureActive(domain);

                        var keys = (domain.DnssecKeys ?? new List<DnssecKey>())
                            .Select(key => new DnssecKey
                            {
                                Alg = key.Alg,
                                Flags = key.Flags,
                                Protocol = key.Protocol,
                                PubKey = key.PubKey,
                                Readonly = key.Readonly
                            })
                            .ToList();

                        if (keys.Any(key => string.Equals(key.PubKey, pubKey, StringComparison.Ordinal)))
                        {
                            return new ProviderResponse
                            {
                                Success = true
                            };
                        }

                        keys.Add(new DnssecKey
                        {
                            Alg = ParseInt(algo, "algorithm"),
                            Flags = ParseInt(flag, "flag"),
                            Protocol = 3,
                            PubKey = pubKey,
                            Readonly = 0
                        });

                        await UpdateDomainAsync(token, domain, keys, enableDnssec: true);
                        return new ProviderResponse
                        {
                            Success = true
                        };
                    });
                });
            }
            catch (Exception e)
            {
                return new ProviderResponse
                {
                    Success = false,
                    Error = e.Message
                };
            }
        }

        public ProviderResponse DeleteKey(DomainData domainData, string flag, string algo, string pubKey)
        {
            if (!TryValidateDomain(domainData, out var validationError))
            {
                return new ProviderResponse
                {
                    Success = false,
                    Error = validationError
                };
            }

            if (string.IsNullOrWhiteSpace(pubKey))
            {
                return new ProviderResponse
                {
                    Success = false,
                    Error = "DNSSEC public key is required."
                };
            }

            try
            {
                return Sync(async () =>
                {
                    return await AuthorizedAsync(LoginAsync, async token =>
                    {
                        var domain = await GetDomainAsync(token, domainData);
                        EnsureActive(domain);

                        var existingKeys = domain.DnssecKeys ?? new List<DnssecKey>();
                        var remainingKeys = existingKeys
                            .Where(key => !string.Equals(key.PubKey, pubKey, StringComparison.Ordinal))
                            .ToList();

                        if (remainingKeys.Count == existingKeys.Count)
                        {
                            return new ProviderResponse
                            {
                                Success = false,
                                Error = "DNSSEC key not found on the domain."
                            };
                        }

                        await UpdateDomainAsync(token, domain, remainingKeys, enableDnssec: remainingKeys.Count > 0);
                        return new ProviderResponse
                        {
                            Success = true
                        };
                    });
                });
            }
            catch (Exception e)
            {
                return new ProviderResponse
                {
                    Success = false,
                    Error = e.Message
                };
            }
        }

        public void Close()
        {
            // The shared HttpClient is stateless and thread-safe; there is no session to close.
        }

        private static async Task<T> AuthorizedAsync<T>(Func<Task<string>> login, Func<string, Task<T>> request)
        {
            var token = await login();

            try
            {
                return await request(token);
            }
            catch (OpenproviderAuthException)
            {
                // The token may have expired between login and the request. Re-login once and retry.
                token = await login();
                return await request(token);
            }
        }

        private static RegistryDomainInfo ErrorInfo(string message)
        {
            return new RegistryDomainInfo
            {
                Error = message,
                NameServers = new List<string>(),
                RegistryDnsSecs = new List<RegistryDnsSec>()
            };
        }

        private async Task<string> LoginAsync()
        {
            if (!Uri.TryCreate(_baseUrl, UriKind.Absolute, out _))
            {
                throw new OpenproviderException("Openprovider URL is invalid.");
            }

            var request = new LoginRequest
            {
                Username = _username,
                Password = _password,
                Ip = "0.0.0.0"
            };

            var data = await SendAsync<LoginResponseData>(
                null,
                HttpMethod.Post,
                $"{_baseUrl}/auth/login",
                request);

            return data.Token
                ?? throw new OpenproviderException("Openprovider login did not return a token.");
        }

        private async Task<DomainRecord> GetDomainAsync(string token, DomainData domainData)
        {
            var fullName = FormatDomain(domainData.NameWithoutTld, domainData.Tld);
            var urls = new[]
            {
                $"{_baseUrl}/domains?full_name={Uri.EscapeDataString(fullName)}&limit=1",
                $"{_baseUrl}/domains?domain_names={Uri.EscapeDataString(fullName)}&limit=1"
            };

            foreach (var url in urls)
            {
                var list = await SendAsync<ListDomainsData>(token, HttpMethod.Get, url);
                var match = list.Results.FirstOrDefault(domain => IsSameDomain(domain, domainData));
                if (match == null)
                {
                    continue;
                }

                return await SendAsync<DomainRecord>(token, HttpMethod.Get, $"{_baseUrl}/domains/{match.Id}");
            }

            throw new OpenproviderNotFoundException($"Domain '{fullName}' was not found.");
        }

        private async Task UpdateDomainAsync(string token, DomainRecord domain, List<DnssecKey> keys, bool enableDnssec)
        {
            var payload = new UpdateDomainRequest
            {
                Domain = new DomainRef
                {
                    Name = domain.Domain.Name,
                    Extension = domain.Domain.Extension
                },
                IsDnssecEnabled = enableDnssec,
                DnssecKeys = keys
            };

            await SendAsync<UpdateDomainResult>(token, HttpMethod.Put, $"{_baseUrl}/domains/{domain.Id}", payload);
        }

        private static async Task<T> SendAsync<T>(string? token, HttpMethod method, string url, object? payload = null)
        {
            using var request = new HttpRequestMessage(method, url);
            if (token != null)
            {
                request.Headers.Authorization = new AuthenticationHeaderValue("Bearer", token);
            }

            if (payload != null)
            {
                var json = JsonSerializer.Serialize(payload, payload.GetType(), JsonOptions);
                request.Content = new StringContent(json, Encoding.UTF8, "application/json");
            }

            using var response = await HttpClient.SendAsync(request);
            return await ReadEnvelopeAsync<T>(response);
        }

        private static async Task<T> ReadEnvelopeAsync<T>(HttpResponseMessage response)
        {
            var body = await response.Content.ReadAsStringAsync();
            ApiResponse<T>? envelope = null;

            if (!string.IsNullOrWhiteSpace(body))
            {
                try
                {
                    envelope = JsonSerializer.Deserialize<ApiResponse<T>>(body, JsonOptions);
                }
                catch (JsonException)
                {
                    envelope = null;
                }
            }

            if (!response.IsSuccessStatusCode)
            {
                var message = envelope?.Desc;
                if (string.IsNullOrWhiteSpace(message))
                {
                    message = Truncate(body);
                }

                if (response.StatusCode == HttpStatusCode.NotFound)
                {
                    throw new OpenproviderNotFoundException(message ?? "Domain not found.");
                }

                if (response.StatusCode == HttpStatusCode.Unauthorized)
                {
                    throw new OpenproviderAuthException(message ?? "Authentication failed.");
                }

                throw new OpenproviderException($"HTTP {(int)response.StatusCode} {response.ReasonPhrase}: {message}");
            }

            if (envelope == null)
            {
                throw new OpenproviderException($"Empty or invalid JSON response (HTTP {(int)response.StatusCode}).");
            }

            if (envelope.Code != 0)
            {
                if (envelope.Code == 13)
                {
                    throw new OpenproviderNotFoundException(envelope.Desc ?? "Domain not found.");
                }

                if (envelope.Code == 196)
                {
                    throw new OpenproviderAuthException(envelope.Desc ?? "Authentication failed.");
                }

                throw new OpenproviderException(envelope.Desc ?? "Openprovider request failed.");
            }

            if (envelope.Data == null)
            {
                throw new OpenproviderException("Openprovider response did not contain data.");
            }

            return envelope.Data;
        }

        private static string NormalizeBaseUrl(string? url)
        {
            if (string.IsNullOrWhiteSpace(url))
            {
                return "";
            }

            var trimmed = url.Trim().TrimEnd('/');

            if (trimmed.EndsWith("/v1beta", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed[..^7] + "/v1";
            }

            if (trimmed.EndsWith("/v1", StringComparison.OrdinalIgnoreCase))
            {
                return trimmed;
            }

            return trimmed + "/v1";
        }

        private static bool TryValidateDomain(DomainData? domainData, out string error)
        {
            if (domainData == null)
            {
                error = "Domain data is invalid: domain data is null.";
                return false;
            }

            if (string.IsNullOrWhiteSpace(domainData.NameWithoutTld) || string.IsNullOrWhiteSpace(domainData.Tld))
            {
                error = "Domain data is invalid: missing TLD or name (ensure TopLevelDomain is loaded).";
                return false;
            }

            error = "";
            return true;
        }

        private static string FormatDomain(string name, string extension) => $"{name}.{extension}";

        private static bool IsSameDomain(DomainRecord domain, DomainData domainData)
        {
            return string.Equals(domain.Domain.Name, domainData.NameWithoutTld, StringComparison.OrdinalIgnoreCase)
                && string.Equals(domain.Domain.Extension, domainData.Tld, StringComparison.OrdinalIgnoreCase);
        }

        private static int ParseInt(string value, string name)
        {
            if (!int.TryParse(value, out var result))
            {
                throw new OpenproviderException($"Invalid DNSSEC {name}: '{value}'.");
            }

            return result;
        }

        private static void EnsureActive(DomainRecord domain)
        {
            if (!string.Equals(domain.Status, "ACT", StringComparison.OrdinalIgnoreCase))
            {
                throw new OpenproviderException($"Domain is found but is not active (Domain Status = {domain.Status})");
            }
        }

        private static string Truncate(string? value, int maxLength = 500)
        {
            if (string.IsNullOrEmpty(value))
            {
                return "";
            }

            return value.Length <= maxLength ? value : value[..maxLength] + "...";
        }

        private static T Sync<T>(Func<Task<T>> action)
        {
            return action().GetAwaiter().GetResult();
        }

        private static ProviderResponse Error(string message)
        {
            return new ProviderResponse
            {
                Success = false,
                Error = message
            };
        }

        private class OpenproviderException : Exception
        {
            public OpenproviderException(string message) : base(message)
            {
            }
        }

        private sealed class OpenproviderNotFoundException : OpenproviderException
        {
            public OpenproviderNotFoundException(string message) : base(message)
            {
            }
        }

        private sealed class OpenproviderAuthException : OpenproviderException
        {
            public OpenproviderAuthException(string message) : base(message)
            {
            }
        }
    }
}