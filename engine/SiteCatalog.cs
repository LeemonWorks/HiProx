static partial class SiteProbe {
 // Pref uses Catalog.Keys for its defaults. Keep the original ten in their original order.
 internal static readonly Dictionary<string,string> Catalog=new(){
  ["claude.ai"]="Claude",["chatgpt.com"]="ChatGPT",["gemini.google.com"]="Gemini",
  ["www.google.com"]="Google",["www.youtube.com"]="YouTube",["github.com"]="GitHub",
  ["x.com"]="X",["www.wikipedia.org"]="Wikipedia",["www.bing.com"]="Bing",["www.microsoft.com"]="Microsoft"
 };
 internal static readonly Dictionary<string,(string Name,string Icon)> Presets=new(){
  ["grok.com"]=("Grok","G"),["telegram.org"]=("Telegram","T"),["discord.com"]=("Discord","D"),
  ["www.disneyplus.com"]=("Disney+","D+"),["www.tiktok.com"]=("TikTok","♪"),["hub.docker.com"]=("Docker Hub","DH"),["www.amazon.com"]=("Amazon","a"),
  ["www.perplexity.ai"]=("Perplexity","P"),["copilot.microsoft.com"]=("Copilot","✦"),
  ["www.deepseek.com"]=("DeepSeek","D"),["huggingface.co"]=("Hugging Face","🤗"),
  ["stackoverflow.com"]=("Stack Overflow","▤"),["gitlab.com"]=("GitLab","GL"),
  ["www.npmjs.com"]=("npm","npm"),["www.cloudflare.com"]=("Cloudflare","☁"),
  ["www.reddit.com"]=("Reddit","R"),["www.instagram.com"]=("Instagram","◎"),
  ["www.facebook.com"]=("Facebook","f"),["www.linkedin.com"]=("LinkedIn","in"),
  ["www.netflix.com"]=("Netflix","N"),["www.twitch.tv"]=("Twitch","▣"),
  ["open.spotify.com"]=("Spotify","≋"),["www.apple.com"]=("Apple","A"),
  ["www.bbc.com"]=("BBC","BBC"),["www.nytimes.com"]=("The New York Times","T")
 };
}
