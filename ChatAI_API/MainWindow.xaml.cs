using System.Diagnostics;
using System.Net.Http;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Navigation;
using System.Windows.Shapes;
using System.IO;
using Newtonsoft.Json.Linq;
using log4net;

[assembly: log4net.Config.XmlConfigurator(Watch = true)]
namespace ChatAI_API
{
    /// <summary>
    /// Interaction logic for MainWindow.xaml
    /// </summary>
    public partial class MainWindow : Window
    {
        private static readonly ILog Logger = LogManager.GetLogger(typeof(MainWindow));

        private static readonly string BASE_URL = "https://api.deepseek.com";
        private static readonly string USER_KEY = "sk-364ea5767be34c54a13b0a617b7a1ddc";//sk-2de55ab15d4d444e847704283ffb4d65

        private JObject RequestContent;
        private readonly HttpClient client;
        private HttpResponseMessage response;
        
        public MainWindow()
        {
            InitializeComponent();
            //Trace.Listeners.Clear();
            Trace.Listeners.Add(new Log4NetTraceListener());

            var handler = new HttpClientHandler()
            {
                MaxConnectionsPerServer = 10
            };

            client = new HttpClient(handler);
            client.Timeout = TimeSpan.FromMinutes(5);  // 设置超时时间

            client.DefaultRequestHeaders.Connection.Clear();
            client.DefaultRequestHeaders.Connection.Add("keep-alive");

            Logger.Info("ChatAI API Client initialized.");
        }

        private async void Window_Loaded(object sender, RoutedEventArgs e)
        {
            Logger.Info("Loading request content.");

            RequestContent = JObject.Parse(File.ReadAllText("Resources/chat_request.json"));

            var messages = RequestContent["messages"] as JArray;
            if (messages?.Count > 0)
            {
                messages[0]["content"] = File.ReadAllText(messages[0]["content"].ToString());
                TextBox_Prompt.Text = messages[0]["content"].ToString();
            }

            Trace.WriteLine(RequestContent.ToString());
            Trace.TraceInformation("Request content loaded.");
            Trace.TraceWarning("Request content loaded.");
            Trace.TraceError("Request content loaded.");
            //Trace.Fail("Request content loaded.", "Request content loaded.");
        }

        private async void Request(string text)
        {
            TextBox_Output.Text = "";

            var request = new HttpRequestMessage(HttpMethod.Post, "https://api.deepseek.com/chat/completions");
            request.Headers.Add("Accept", "application/json");
            request.Headers.Add("Authorization", $"Bearer {USER_KEY}");

            var messages = RequestContent["messages"] as JArray;
            messages?.Add(new JObject() { { "role", "user" }, { "content", text } });
            Trace.WriteLine($"Request: \r\n{RequestContent.ToString()}");

            request.Content = new StringContent(RequestContent.ToString(), Encoding.UTF8, "application/json");

            response = await client.SendAsync(request);
            var responseContent = await response.Content.ReadAsStringAsync();
            Trace.WriteLine($"Respose: \r\n{responseContent}");
            if (string.IsNullOrWhiteSpace(responseContent))
            {
                TextBox_Output.Text = "Null response";
                return;
            }

            JObject result = JObject.Parse(responseContent);
            TextBox_Output.Text = result.ToString();

            var choices = result["choices"] as JArray;
            if (choices?.Count > 0 && choices[0]["message"] is JObject message)
            {
                messages.Add(message);
            }           
        }

        static string JsonContentToString(JsonContent jsonContent)
        {
            // 使用 JsonSerializer 来格式化输出
            var jsonObject = jsonContent.ReadFromJsonAsync<object>().Result;  // 反序列化成对象
            return JsonSerializer.Serialize(jsonObject, new JsonSerializerOptions
            {
                WriteIndented = true // 设置缩进
            });
        }

        private void Button_Click(object sender, RoutedEventArgs e)
        {
            var control = sender as Button;
            if (control == null) return;

            if (control == Button_Submit)
            {
                Request(TextBox_Input.Text);
            }
        }
    }
}