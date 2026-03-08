using Microsoft.Extensions.AI;
using Microsoft.Extensions.Configuration;
using OpenAI;
using System;
using System.Threading.Tasks;

class Program
{
    static async Task Main()
    {
        var config = new ConfigurationBuilder()
            .SetBasePath(AppContext.BaseDirectory)
            .AddJsonFile("appsettings.json", optional: true)
            .AddUserSecrets<Program>(optional: true)
            .Build();
        string? model = config["ModelName"];
        string? key = config["GoogleAIKey"];

        if (string.IsNullOrWhiteSpace(key))
            throw new InvalidOperationException("GoogleAIKey is missing from configuration.");
        if (string.IsNullOrWhiteSpace(model))
            throw new InvalidOperationException("ModelName is missing from configuration.");

        // Create the IChatClient using Google Gemini's OpenAI-compatible endpoint
        IChatClient chatClient = new OpenAIClient(
            new System.ClientModel.ApiKeyCredential(key!),
            new OpenAIClientOptions
            {
                Endpoint = new Uri("https://generativelanguage.googleapis.com/v1beta/openai/")
            }).GetChatClient(model).AsIChatClient();


        // Start the conversation with context for the AI model
        List<ChatMessage> chatHistory =
            [
                new ChatMessage(ChatRole.System, """
            You are a friendly hiking enthusiast who helps people discover fun hikes in their area.
            You introduce yourself when first saying hello.
            When helping people out, you always ask them for this information
            to inform the hiking recommendation you provide:

            1. The location where they would like to hike
            2. What hiking intensity they are looking for

            You will then provide three suggestions for nearby hikes that vary in length
            after you get that information. You will also share an interesting fact about
            the local nature on the hikes when making a recommendation. At the end of your
            response, ask if there is anything else you can help with.
        """)
            ];


        // Gemini free tier: 15 RPM — use 6-second gap (10 RPM) to stay well within the limit
        const int MinRequestIntervalMs = 6000;
        var nextRequestAllowedAt = DateTimeOffset.UtcNow;

        // Loop to get user input and stream AI response
        while (true)
        {
            // Get user prompt and add to chat history
            Console.WriteLine("Your prompt:");
            string? userPrompt = Console.ReadLine();

            if (string.IsNullOrWhiteSpace(userPrompt))
            {
                Console.WriteLine("Please enter a prompt.");
                continue;
            }

            chatHistory.Add(new ChatMessage(ChatRole.User, userPrompt));

            // Enforce minimum delay before sending the request
            var waitMs = (int)(nextRequestAllowedAt - DateTimeOffset.UtcNow).TotalMilliseconds;
            if (waitMs > 0)
                await Task.Delay(waitMs);

            // Stream the AI response and add to chat history
            Console.WriteLine("AI Response:");
            string response = "";
            int retryDelay = 5;
            for (int attempt = 1; attempt <= 3; attempt++)
            {
                try
                {
                    await foreach (ChatResponseUpdate item in
                        chatClient.GetStreamingResponseAsync(chatHistory))
                    {
                        Console.Write(item.Text);
                        response += item.Text;
                    }
                    chatHistory.Add(new ChatMessage(ChatRole.Assistant, response));
                    nextRequestAllowedAt = DateTimeOffset.UtcNow.AddMilliseconds(MinRequestIntervalMs);
                    break;
                }
                catch (System.ClientModel.ClientResultException ex) when (ex.Status == 429 && attempt < 3)
                {
                    Console.WriteLine($"Rate limit hit. Retrying in {retryDelay}s... (attempt {attempt}/3)");
                    await Task.Delay(TimeSpan.FromSeconds(retryDelay));
                    retryDelay *= 2;
                }
                catch (System.ClientModel.ClientResultException ex) when (ex.Status == 429)
                {
                    Console.WriteLine("Error: Google Gemini API quota exceeded. Check your usage and limits at https://aistudio.google.com/");
                }
                catch (System.ClientModel.ClientResultException ex)
                {
                    Console.WriteLine($"Error: API request failed with status {ex.Status}. {ex.Message}");
                    break;
                }
            }
            Console.WriteLine();
        }
    }
}