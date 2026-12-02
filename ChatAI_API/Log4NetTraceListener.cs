using System;
using System.Collections.Generic;
using System.Diagnostics;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using log4net;

namespace ChatAI_API
{
    public class Log4NetTraceListener : System.Diagnostics.TraceListener
    {
        private readonly ILog _logger;

        public Log4NetTraceListener()
        {
            _logger = LogManager.GetLogger(typeof(Log4NetTraceListener));
            //_logger = LogManager.GetLogger(System.Reflection.MethodBase.GetCurrentMethod().DeclaringType);
        }

        public Log4NetTraceListener(ILog logger)
        {
            _logger = logger;
        }

        public override void Write(string? message)
        {
            _logger.Debug(message);
        }

        public override void WriteLine(string? message)
        {
            _logger.Debug(message);
        }

        public override void Fail(string? message, string? detailMessage)
        {
            _logger.Error($"Trace.Fail: {message} - {detailMessage}");

            //Trace.TraceInformation("aa");
        }

        public override void TraceEvent(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, string? message)
        {
            switch (eventType)
            {
                case TraceEventType.Critical:
                    _logger.Fatal(message);
                    break;

                case TraceEventType.Error:
                    _logger.Error(message);
                    break;

                case TraceEventType.Warning:
                    _logger.Warn(message);
                    break;

                case TraceEventType.Information:
                    _logger.Info(message);
                    break;

                case TraceEventType.Verbose:
                    _logger.Debug(message);
                    break;

                default:
                    _logger.Debug(message);
                    break;
            }

            //base.TraceEvent(eventCache, source, eventType, id, message);
        }

        public override void TraceData(TraceEventCache? eventCache, string source, TraceEventType eventType, int id, object? data)
        {
            if (data == null)
            {
                return;
            }

            if (data is string message)
            {
                TraceEvent(eventCache, source, eventType, id, message);
            }
            else
            {
                _logger.Info(data.ToString());
            }
        }

    }
}
