using System;
using System.Linq;
using System.IO;
using System.Collections.Generic;
using System.Web.Script.Serialization;

namespace OgConect {
 public sealed partial class ProxyEngine {
    internal static bool NetworkClock(Profile p) {
        return p!=null && p.Protocol=="vmess" && p.ExtraOutbound==null && !p.MultiMode &&
            new[]{"raw","ws","grpc","httpupgrade"}.Contains(p.Network);
    }
    internal static string ClockCore {get {return Path.Combine(Bundle.Root,"core","sing-box.exe");}}
    internal static string VmConfig(Profile p,int port,string password,Routing routing,int socksPort,string secret) {
        var proxy=Fields("type","vmess","tag","proxy","server",p.Host,"server_port",p.Port,"uuid",p.Credential,"security",p.Cipher);
        if(p.Security=="tls"){
            var tls=Fields("enabled",true,"server_name",string.IsNullOrEmpty(p.ServerName)?p.Host:p.ServerName);
            if(p.Alpn!=null && p.Alpn.Length>0)tls.Add("alpn",p.Alpn);
            if(!string.IsNullOrEmpty(p.Fingerprint))tls.Add("utls",Fields("enabled",true,"fingerprint",p.Fingerprint));
            proxy.Add("tls",tls);
        }
        if(p.Network!="raw"){
            var transport=Fields("type",p.Network);
            if(p.Network=="grpc")transport["service_name"]=p.ServiceName;
            else {
                transport["path"]=p.Path;
                if(!string.IsNullOrEmpty(p.TransportHost)){
                    if(p.Network=="ws") transport.Add("headers",Fields("Host",p.TransportHost));
                    else transport.Add("host",p.TransportHost);
                }
            }
            proxy.Add("transport",transport);
        }
        var inbound=new List<object>{new {type="http",listen="127.0.0.1",listen_port=port,users=new[]{new {username="local",password=password}}}};
        if(socksPort>0)inbound.Add(new {type="socks",listen="127.0.0.1",listen_port=socksPort,users=new[]{new {username="local",password=secret}}});
        var json=new JavaScriptSerializer();
        var source=json.Deserialize<Dictionary<string,object>>(json.Serialize((routing??new Routing()).Configuration()));
        var rules=new List<object>();
        if(socksPort>0)rules.Add(new {action="sniff",timeout="300ms"});
        string final="proxy";
        foreach(Dictionary<string,object> entry in (System.Collections.IEnumerable)source["rules"]){
            var dest=(string)entry["outboundTag"];
            if(entry.ContainsKey("network")){final=dest;continue;}
            var rule=dest=="block"?Fields("action","reject"):Fields("action","route","outbound",dest);
            if(entry.ContainsKey("domain")){
                var domains=((System.Collections.IEnumerable)entry["domain"]).Cast<string>().ToArray();
                bool exact=domains[0].StartsWith("full:");
                rule.Add(exact?"domain":"domain_suffix",domains.Select(d=>d.Substring(d.IndexOf(':')+1)).ToArray());
            }else {
                var ips=((System.Collections.IEnumerable)entry["ip"]).Cast<string>().ToArray();
                if(ips[0]=="geoip:ir"){
                    using(var reader=new StreamReader(typeof(ProxyEngine).Assembly.GetManifestResourceStream("iran.txt")))
                        ips=reader.ReadToEnd().Split(new[]{'\r','\n'},StringSplitOptions.RemoveEmptyEntries);
                }
                rule.Add("ip_cidr",ips);
            }
            rules.Add(rule);
        }
        return json.Serialize(new {
            log=new {level="warn"},
            ntp=new { enabled=true,server="162.159.200.1",server_port=123,interval="30m",write_to_system=false },
            inbounds=inbound,outbounds=new object[]{proxy,new {type="direct",tag="direct"}},
            route=new {rules=rules,final=final}
        });
    }
 }
}
