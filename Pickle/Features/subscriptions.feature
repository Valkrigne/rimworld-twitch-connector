Feature: Subscriptions get the chat their filter asks for

  Background:
    Given the save "twitch-connector-colony" is loaded
    And the Twitch connection is simulated

  Scenario: a keyword filter matches anywhere in the message, ignoring case
    Given a subscription "joins" to messages containing "!join"
    When this arrives at once: "alice: !join | bob: hello | carol: let me !JOIN too"
    Then subscription "joins" got "chat:alice:!join, chat:carol:let me !JOIN too"

  Scenario: a user filter matches the login, ignoring case and a leading @
    Given a subscription "alice" to messages from "@Alice"
    When this arrives at once: "alice: one | bob: two | alice: three"
    Then subscription "alice" got "chat:alice:one, chat:alice:three"

  Scenario: subscriptions don't get notices
    Given a subscription "all" to all chat
    When this arrives at once: "alice: hi | bob sub"
    Then subscription "all" got "chat:alice:hi"

  Scenario: chat bots are left out unless asked for
    Given a subscription "people" to all chat
    And a subscription "everyone" to all chat, bots included
    When the chat bot "nightbot" posts "Follow the channel!" in chat
    And "alice" posts "hi" in chat
    Then subscription "people" got "chat:alice:hi"
    And subscription "everyone" got "chat:nightbot:Follow the channel!, chat:alice:hi"
    And the events raised were "chat:nightbot:Follow the channel!, chat:alice:hi"

  Scenario: a subscription can stop itself from its handler
    Given a subscription "once" that stops after one message
    And a subscription "all" to all chat
    When this arrives at once: "alice: one | bob: two"
    Then subscription "once" got "chat:alice:one"
    And subscription "all" got "chat:alice:one, chat:bob:two"

  Scenario: a stopped subscription gets nothing more
    Given a subscription "all" to all chat
    When "alice" posts "one" in chat
    And subscription "all" is stopped
    And "alice" posts "two" in chat
    Then subscription "all" got "chat:alice:one"
