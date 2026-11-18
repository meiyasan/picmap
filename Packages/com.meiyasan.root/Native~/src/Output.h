// Where the bridge's answers go.
//
// ROOT and Cling print to stdout freely (banner, warnings, Cling diagnostics). If the bridge's
// JSON shared that stream, one stray line would corrupt a frame. So at startup the original stdout
// is duplicated to a private descriptor, stdout itself is pointed at stderr, and only this module
// writes to the private descriptor. Everything ROOT says lands on stderr where Unity logs it.
#pragma once

#include <nlohmann/json.hpp>
#include <string>

namespace rb {

using Json = nlohmann::json;

// Call once, before ROOT is touched. Returns false if the redirection failed; the bridge then
// refuses to run rather than risk interleaving.
bool ClaimStdout();

// Call once, after ROOT is initialised. From then on:
//  - every ROOT warning and error is still printed on stderr and is also remembered, so the answer
//    document can carry it ("rootMessages") and Unity can show why ROOT refused a file;
//  - a ROOT Fatal, which would abort(), becomes a failure document and exit code 1;
//  - a crash inside ROOT (SIGSEGV, SIGBUS, SIGABRT, ...) writes a failure document before ROOT's
//    own handler prints its stack trace. The bridge never dies without an answer.
void InstallGuards();

// Writes one JSON document followed by a newline to the private descriptor and flushes. ROOT's
// remembered warnings and errors are attached as "rootMessages" when there are any.
void Emit(const Json &document);

// Diagnostic line on stderr, prefixed so Unity can separate bridge messages from ROOT's.
void Note(const std::string &message);

// A failure document that Unity recognises, then exit code 1.
[[noreturn]] void Fail(const std::string &message, int code = 1);

} // namespace rb
