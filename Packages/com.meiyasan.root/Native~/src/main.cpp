// root-bridge — the only process in RootView that links ROOT.
//
// Unity never loads ROOT in-process: ROOT's Fatal/assert paths would take the Editor down, a loaded
// dylib never unloads, and native state would outlive domain reloads. Instead the Editor runs this
// executable per task and reads one JSON document (or, later, a stream of frames) from it.
//
//   root-bridge capabilities              what this build can do, with the ROOT version it links
//   root-bridge style                     ROOT's colours, palettes, line and marker styles, queried
//   root-bridge pdg                       the particle table from TDatabasePDG
//   root-bridge inspect <geometry> [...]  counts, vis attributes and a tessellation report
//   root-bridge convert <geometry> --out  the geometry as a ROOT-free bundle for Unity
//   root-bridge raycast <geometry> ...    a reference depth image made by ROOT's navigator
//
// Exit code 0 with {"ok":true,...} on success; any other exit code comes with {"ok":false,"error"}.
#include "Commands.h"
#include "Output.h"

#include <TROOT.h>
#include <TError.h>

#include <cstring>

namespace {

void Usage()
{
   std::string names;
   for (const rb::Command &command : rb::Commands())
      names += (names.empty() ? "" : "|") + std::string(command.name);
   rb::Note("usage: root-bridge <" + names + "> [options]");
}

} // namespace

int main(int argc, char **argv)
{
   if (!rb::ClaimStdout()) {
      fprintf(stderr, "root-bridge: could not claim stdout\n");
      return 2;
   }
   if (argc < 2) {
      Usage();
      rb::Fail("missing command", 2);
   }

   // Batch mode: no graphics system is ever initialised. ROOT still prints its own diagnostics to
   // stderr, which is where Unity expects them.
   gROOT->SetBatch(kTRUE);
   gErrorIgnoreLevel = kWarning;
   rb::InstallGuards();

   const std::string command = argv[1];
   const rb::Command *found = nullptr;
   for (const rb::Command &candidate : rb::Commands())
      if (command == candidate.name)
         found = &candidate;
   if (!found) {
      Usage();
      rb::Fail("unknown command: " + command, 2);
   }

   rb::Args args;
   for (int i = 2; i < argc; ++i)
      args.emplace_back(argv[i]);
   return found->run(args);
}

namespace rb {

const std::vector<Command> &Commands()
{
   static const std::vector<Command> all{
      {"capabilities", CmdCapabilities}, {"style", CmdStyle}, {"pdg", CmdPdg},
      {"inspect", CmdInspect},           {"convert", CmdConvert}, {"raycast", CmdRaycast},
      {"propagate", CmdPropagate},     {"hist", CmdHist},
      {"export", CmdExport},             {"materials", CmdMaterials},
      {"podio", CmdPodio},               {"scored", CmdScored},
      {"flat", CmdFlat},
   };
   return all;
}

std::string OptionValue(const Args &args, const std::string &name, const std::string &fallback)
{
   for (size_t i = 0; i + 1 < args.size(); ++i)
      if (args[i] == name)
         return args[i + 1];
   return fallback;
}

bool HasFlag(const Args &args, const std::string &name)
{
   for (const auto &a : args)
      if (a == name)
         return true;
   return false;
}

std::string Positional(const Args &args, size_t index)
{
   size_t seen = 0;
   for (size_t i = 0; i < args.size(); ++i) {
      if (args[i].rfind("--", 0) == 0) {
         // An option followed by a value consumes the value, unless the value is itself an option
         // or the option is a known bare flag.
         static const char *const bareFlags[] = {"--verbose", "--per-shape", "--no-mesh", "--no-reference"};
         bool bare = false;
         for (auto f : bareFlags)
            if (args[i] == f)
               bare = true;
         if (!bare && i + 1 < args.size() && args[i + 1].rfind("--", 0) != 0)
            ++i;
         continue;
      }
      if (seen++ == index)
         return args[i];
   }
   return "";
}

} // namespace rb
