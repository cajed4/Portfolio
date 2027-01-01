# VITIA Support Portal

A clickable front-end mock-up of a customer support portal for VITIA, a healthcare client, from a Fall 2026 Software Engineering team project.

![Support portal home page](./screenshots/home.png)

## My role

This folder holds the design mock-up. The team's production code lives in a separate team repository. On the full project I:

- Developed the front end of VITIA's website
- Implemented and tested back-end features, including an image-upload support-ticket panel and an LLM chatbot integrated through an API
- Led an Agile/Scrum sprint: reviewed code, merged pull requests, and managed the GitHub project board

## What the mock-up covers

- **Help center:** guides by topic, with an article page and a "was this helpful?" prompt
- **Ticket form:** identify by email or customer ID, with validation and a confirmation page
- **My Tickets:** sign-in, ticket progress, and the conversation with support
- **Staff console:** ticket queue with search and a status filter, plus internal notes that customers never see
- **Assistant widget:** shows how a chatbot hands off to a ticket

![Staff console](./screenshots/staff.png)

## Running it

Open `index.html` in a browser. There is no build step.

## Tech

HTML5, CSS3, vanilla JavaScript split into small files by feature

## Status

Design mock-up. All names, tickets, and emails are made up, the sign-in accepts anything, and the assistant's replies are scripted. Nothing is sent or stored.
