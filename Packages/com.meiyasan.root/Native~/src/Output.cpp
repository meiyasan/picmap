#include "Output.h"

#include <TError.h>
#include <TROOT.h>

#include <csignal>
#include <cstdio>
#include <cstdlib>
#include <cstring>
#include <deque>
#include <unistd.h>

namespace rb {

namespace {

FILE *gOut = nullptr;
int gOutFd = -1;
bool gAnswered = false;

std::deque<std::string> gRootMessages;
size_t gRootErrors = 0;
constexpr size_t kMaxRootMessages = 24;

const char *LevelName(Int_t level)
{
   if (level >= kFatal) return "Fatal";
   if (level >= kSysError) return "SysError";
   if (level >= kBreak) return "Break";
   if (level >= kError) return "Error";
   return "Warning";
}

void RootErrorHandler(Int_t level, Bool_t abort, const char *location, const char *message)
{
   if (level >= kError)
      ++gRootErrors;
   // A command that expects some of ROOT's warnings (podio: "no dictionary", by design) raises the level.
   if (level >= kWarning && level >= gErrorIgnoreLevel) {
      std::string line = std::string(LevelName(level)) + " in <" + (location ? location : "") + ">: " +
                         (message ? message : "");
      if (gRootMessages.size() == kMaxRootMessages)
         gRootMessages.pop_front();
      gRootMessages.push_back(std::move(line));
   }
   // ROOT's own handler still does the printing, but is never allowed to abort the process.
   DefaultErrorHandler(level, kFALSE, location, message);
   if (abort || level >= kFatal)
      Fail(std::string("ROOT fatal error in <") + (location ? location : "") + ">: " + (message ? message : ""));
}

struct sigaction gPrevious[NSIG];

// Async-signal-safe: one write() of a prepared line, then hand over to whatever was installed
// before (ROOT's handler, which prints the stack trace on stderr and exits).
void CrashHandler(int signal)
{
   if (!gAnswered && gOutFd >= 0) {
      const char *name = signal == SIGSEGV ? "SIGSEGV" : signal == SIGBUS ? "SIGBUS" : signal == SIGABRT ? "SIGABRT"
                         : signal == SIGFPE ? "SIGFPE" : signal == SIGILL ? "SIGILL" : "signal";
      char line[200];
      const int n = snprintf(line, sizeof line,
                             "{\"ok\":false,\"crashed\":true,\"error\":\"ROOT crashed (%s); see stderr for its stack trace\"}\n",
                             name);
      if (n > 0) {
         ssize_t ignored = write(gOutFd, line, size_t(n));
         (void)ignored;
      }
      gAnswered = true;
   }
   sigaction(signal, &gPrevious[signal], nullptr);
   raise(signal);
}

} // namespace

void InstallGuards()
{
   (void)gROOT; // make sure ROOT has installed its own signal handlers first
   SetErrorHandler(RootErrorHandler);
   for (int signal : {SIGSEGV, SIGBUS, SIGABRT, SIGFPE, SIGILL}) {
      struct sigaction action;
      memset(&action, 0, sizeof action);
      action.sa_handler = CrashHandler;
      sigemptyset(&action.sa_mask);
      sigaction(signal, &action, &gPrevious[signal]);
   }
}

bool ClaimStdout()
{
   fflush(stdout);
   int kept = dup(STDOUT_FILENO);
   if (kept < 0)
      return false;
   if (dup2(STDERR_FILENO, STDOUT_FILENO) < 0)
      return false;
   gOutFd = kept;
   gOut = fdopen(kept, "w");
   return gOut != nullptr;
}

void Emit(const Json &document)
{
   FILE *out = gOut ? gOut : stderr;
   Json answer = document;
   if (answer.is_object() && !gRootMessages.empty() && !answer.contains("rootMessages"))
      answer["rootMessages"] = Json(std::vector<std::string>(gRootMessages.begin(), gRootMessages.end()));
   // ROOT often carries on after an error and returns something: TGDMLParse, for one, places a
   // volume at the origin when it cannot resolve its position. An answer that says ok but was
   // produced with ROOT errors must say so, so the caller can refuse to trust it quietly.
   if (answer.is_object() && !answer.contains("rootErrors"))
      answer["rootErrors"] = gRootErrors;
   std::string text = answer.dump();
   gAnswered = true;
   fwrite(text.data(), 1, text.size(), out);
   fputc('\n', out);
   fflush(out);
}

void Note(const std::string &message)
{
   fprintf(stderr, "root-bridge: %s\n", message.c_str());
   fflush(stderr);
}

void Fail(const std::string &message, int code)
{
   Emit(Json{{"ok", false}, {"error", message}});
   Note(message);
   std::exit(code);
}

} // namespace rb
