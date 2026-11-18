// One entry point per sub-command. Each takes the arguments after the command name and returns
// the process exit code. All of them write exactly one JSON document through rb::Emit.
#pragma once

#include <string>
#include <vector>

namespace rb {

using Args = std::vector<std::string>;

int CmdCapabilities(const Args &args);
int CmdStyle(const Args &args);
int CmdPdg(const Args &args);
int CmdInspect(const Args &args);
int CmdConvert(const Args &args);
int CmdRaycast(const Args &args);
int CmdPropagate(const Args &args);
int CmdHist(const Args &args);
int CmdExport(const Args &args);
int CmdMaterials(const Args &args);
int CmdPodio(const Args &args);
int CmdScored(const Args &args);
int CmdFlat(const Args &args);

// The commands this build answers to, in one place: main dispatches on it and `capabilities`
// reports it, so the two cannot disagree.
struct Command {
   const char *name;
   int (*run)(const Args &);
};
const std::vector<Command> &Commands();

// Shared option helpers: `--name value` and `--flag`.
std::string OptionValue(const Args &args, const std::string &name, const std::string &fallback = "");
bool HasFlag(const Args &args, const std::string &name);
// First argument that does not start with "--" and is not the value of a preceding option.
std::string Positional(const Args &args, size_t index = 0);

} // namespace rb
