using JobScraper.Web.Features.CustomScrapers.Logic;
using JobScraper.Web.Features.CustomScrapers.Logic.Validation;
using JobScraper.Web.Features.CustomScrapers.Models;

namespace JobScraper.Web.Features.CustomScrapers;

public static class Setup
{
    public static WebApplicationBuilder AddCustomScraperServices(this WebApplicationBuilder builder)
    {
        builder.Services.AddOptions<ScriptTestOptions>();
        builder.Services.AddSingleton<ScriptContractValidator>();
        builder.Services.AddSingleton<IPublicAddressResolver, PublicAddressResolver>();
        builder.Services.AddSingleton<IPublicPageTransport, PublicPageTransport>();
        builder.Services.AddScoped<ICustomScriptTester, CustomScriptTester>();
        builder.Services.AddScoped<IScriptRepairAgent, ScriptRepairAgent>();
        return builder;
    }
}