using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using InfluxDB.Client;
using InfluxDB.Client.Api.Domain;
using InfluxDB.Client.Writes;
using Microsoft.Extensions.Options;

namespace FanucDataCollector.Services.TimeSeries
{
    public class InfluxDbWriter : ITimeSeriesWriter,IDisposable
    {
        private readonly InfluxDBClient _client;
        private readonly string _bucket;
        private readonly WriteApi _writeApi;

        public InfluxDbWriter(IOptions<InfluxDBOptions> options)
        {
            var config = options.Value;

            // ==================== 推荐的初始化方式 ====================
            var clientOptions = new InfluxDBClientOptions(config.Url)
            {
                Token = config.Token,
                Org = config.Organization          // ← 关键：在这里设置 Organization
            };

            _client = new InfluxDBClient(clientOptions);
            _bucket = config.Bucket;

            // WriteOptions 新写法
            var writeOptions = new WriteOptions
            {
                BatchSize = config.WriteOptions.BatchSize,
                FlushInterval = config.WriteOptions.FlushIntervalMs,
                MaxRetries = config.WriteOptions.MaxRetries
            };

            _writeApi = _client.GetWriteApi(writeOptions);
        }

        public async Task WritePointAsync(TimeSeriesPoint point, CancellationToken cancellationToken = default)
        {
            var dataPoint = PointData
                .Measurement(point.Measurement)
                .Timestamp(point.Timestamp, WritePrecision.Ns);

            foreach (var tag in point.Tags)
                dataPoint = dataPoint.Tag(tag.Key, tag.Value);

            foreach (var field in point.Fields)
                dataPoint = dataPoint.Field(field.Key, field.Value);

            _writeApi.WritePoint(dataPoint, _bucket);   // org 已通过 clientOptions 设置
            await Task.CompletedTask;
        }

        public async Task WritePointsAsync(IEnumerable<TimeSeriesPoint> points, CancellationToken cancellationToken = default)
        {
            var dataPoints = new List<PointData>();

            foreach (var p in points)
            {
                var dp = PointData.Measurement(p.Measurement)
                                  .Timestamp(p.Timestamp, WritePrecision.Ns);

                foreach (var tag in p.Tags)
                    dp = dp.Tag(tag.Key, tag.Value);

                foreach (var field in p.Fields)
                    dp = dp.Field(field.Key, field.Value);

                dataPoints.Add(dp);
            }

            _writeApi.WritePoints(dataPoints, _bucket);
            await Task.CompletedTask;
        }

        public void Dispose()
        {
            _writeApi?.Dispose();
            _client?.Dispose();
        }
    }
}
