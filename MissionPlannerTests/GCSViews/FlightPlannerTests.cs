using Microsoft.VisualStudio.TestTools.UnitTesting;
using MissionPlanner.GCSViews;
using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using MissionPlanner.Utilities;

namespace MissionPlanner.GCSViews.Tests
{
    [TestClass()]
    public class FlightPlannerTests
    {
        [TestMethod()]
        public void MakeRequestTest()
        {
            FlightPlanner flightPlanner = new FlightPlanner();

            const string url = "https://mesonet.agron.iastate.edu/cgi-bin/wms/iowa/rainfall.cgi?VERSION=1.1.1&REQUEST=GetCapabilities&SERVICE=WMS&";
            System.Xml.XmlDocument xmldoc = null;
            Exception failure = null;
            try
            {
                xmldoc = flightPlanner.MakeRequest(url);
            }
            catch (Exception ex)
            {
                // its error box has no handler under test, so a failed request surfaces as "ShowEvent Not Set"
                failure = ex;
            }

            if (xmldoc == null)
            {
                // MakeRequest hides why it failed: ask the server again; no answer is the network, not the code
                try
                {
                    using (var probe = new System.Net.Http.HttpClient {Timeout = TimeSpan.FromSeconds(10)})
                    {
                        probe.DefaultRequestHeaders.Add("User-Agent", "MissionPlannerTests");
                        probe.GetStreamAsync(url).GetAwaiter().GetResult().Dispose();
                    }
                }
                catch (Exception ex)
                {
                    Assert.Inconclusive("The WMS server did not answer, not a code fault: " + ex.Message);
                }

                Assert.Fail("The server answered but MakeRequest failed: " + failure);
            }

            Console.WriteLine(xmldoc.ToJSON());

            Assert.IsNotNull(xmldoc);
        }
    }
}