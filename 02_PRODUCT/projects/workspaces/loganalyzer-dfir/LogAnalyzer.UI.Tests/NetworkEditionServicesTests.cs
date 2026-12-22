using System;
using System.Collections.Generic;
using System.Net;
using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using LogAnalyzer.Core.Models;
using LogAnalyzer.Core.Services.Connectivity;
using LogAnalyzer.Core.Services.Network;
using Xunit;

namespace LogAnalyzer.UI.Tests
{
    [Collection(AppModeCollection.Name)]
    public class NetworkEditionServicesTests
    {
        /// <summary>
        /// Security audit #19: the online threat-intel and Microsoft 365 connectors had no production consumer, interpolated unescaped values into
        /// request URLs and held secrets in plain config objects. They were deleted, as was the SIEM forwarder nobody called; this keeps them from coming back unreviewed.
        /// </summary>
        [Theory]
        [InlineData("LogAnalyzer.Core.Services.Network.LiveThreatIntelService")]
        [InlineData("LogAnalyzer.Core.Services.Network.M365LiveConnectorService")]
        [InlineData("LogAnalyzer.Core.Services.Network.M365AuthConfig")]
        [InlineData("LogAnalyzer.Core.Services.Network.SiemForwarderService")]
        public void Dead_online_connectors_are_not_shipped(string typeName)
        {
            Assert.Null(typeof(LogAnalyzer.Connectors.Collection.UdpSyslogReceiver).Assembly.GetType(typeName));
        }
    }
}
