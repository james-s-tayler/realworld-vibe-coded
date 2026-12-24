// Compiler-context shim for the TlaLink trace compilation.
//
// The server projects compile with SDK implicit usings enabled
// (App/Server/Directory.Build.props: <ImplicitUsings>enable</ImplicitUsings>)
// plus the project-level global usings of Server.Infrastructure/GlobalUsings.cs.
// TlaLink compiles the selected sources directly through Roslyn — no MSBuild,
// no generated GlobalUsings.g.cs — so the same usings are restated here for
// the instrumented copies of TransactionBehavior.cs and UnitOfWork.cs to
// resolve exactly as they do in the real build. This file carries no model
// logic and no bindings; it is compilation context only.
//
// SDK implicit usings (Microsoft.NET.Sdk defaults):
global using System;
global using System.Collections.Generic;
global using System.IO;
global using System.Linq;
global using System.Net.Http;
global using System.Threading;
global using System.Threading.Tasks;

// Server project global usings needed by the bound production sources:
global using Microsoft.AspNetCore.Builder;
global using Microsoft.AspNetCore.Http;
global using Microsoft.EntityFrameworkCore;
global using Microsoft.Extensions.Configuration;
global using Microsoft.Extensions.DependencyInjection;
global using Microsoft.Extensions.Hosting;
global using Microsoft.Extensions.Logging;
global using Microsoft.Extensions.Localization;
global using MediatR;
global using Server.SharedKernel.Result;
global using Ardalis.GuardClauses;