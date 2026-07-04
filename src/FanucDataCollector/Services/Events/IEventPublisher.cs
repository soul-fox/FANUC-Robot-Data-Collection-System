using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;

namespace FanucDataCollector.Services.Events
{
    public interface IEventPublisher
    {
        ValueTask PublishAsync<T>(T @event, CancellationToken cancellationToken = default) where T : class;
    }
}
