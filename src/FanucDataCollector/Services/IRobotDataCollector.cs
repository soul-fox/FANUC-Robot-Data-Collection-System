using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services
{
    public interface IRobotDataCollector
    {
        Task StartCollectingAsync(CancellationToken stoppingToken);
        Task StopCollectingAsync();
    }
}
