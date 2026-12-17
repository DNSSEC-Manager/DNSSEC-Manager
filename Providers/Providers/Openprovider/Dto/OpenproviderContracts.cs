#nullable enable
using System.Collections.Generic;

namespace Providers.Providers.Openprovider.Dto
{
    public class ApiResponse<T>
    {
        public int Code { get; set; }

        public T? Data { get; set; }

        public string? Desc { get; set; }
    }

    public class LoginRequest
    {
        public string Username { get; set; } = "";

        public string Password { get; set; } = "";

        public string Ip { get; set; } = "0.0.0.0";
    }

    public class LoginResponseData
    {
        public string? Token { get; set; }

        public int ResellerId { get; set; }
    }

    public class ListDomainsData
    {
        public List<DomainRecord> Results { get; set; } = new();

        public int Total { get; set; }
    }

    public class DomainRecord
    {
        public int Id { get; set; }

        public string Status { get; set; } = "";

        public string? Dnssec { get; set; }

        public bool IsDnssecEnabled { get; set; }

        public List<DnssecKey>? DnssecKeys { get; set; }

        public List<Nameserver>? NameServers { get; set; }

        public DomainRef Domain { get; set; } = new();

        public string? NsGroup { get; set; }
    }

    public class DomainRef
    {
        public string Name { get; set; } = "";

        public string Extension { get; set; } = "";
    }

    public class Nameserver
    {
        public string Name { get; set; } = "";

        public string? Ip { get; set; }

        public string? Ip6 { get; set; }
    }

    public class DnssecKey
    {
        public int Alg { get; set; }

        public int Flags { get; set; }

        public int Protocol { get; set; }

        public string PubKey { get; set; } = "";

        public int Readonly { get; set; }
    }

    public class UpdateDomainRequest
    {
        public DomainRef Domain { get; set; } = new();

        public bool IsDnssecEnabled { get; set; }

        public List<DnssecKey> DnssecKeys { get; set; } = new();
    }

    public class UpdateDomainResult
    {
        public int Id { get; set; }

        public string Status { get; set; } = "";
    }
}